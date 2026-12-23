using System.Data.Common;
using Iyu.Data;
using Iyu.Data.WriteRules;
using Iyu.Server.OData;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Iyu.MainServer;

/// <summary>
/// Answers a failed write with what kind of failure it was, as an RFC 7807 <c>ProblemDetails</c> (on the OData route,
/// an OData error whose <c>code</c> is the kind) — instead of letting the exception surface as a bare 500.
/// </summary>
/// <remarks>
/// <para>
/// <b>A write rule's refusal</b> (<see cref="WriteRuleViolationException"/>) is <c>422</c> with the rule's code and
/// message — both written for the caller.
/// </para>
/// <para>
/// <b>The data store's refusal</b> (<see cref="DbUpdateException"/>) is classified by the standard SQLSTATE class the
/// provider reports through ADO.NET's <see cref="DbException.SqlState"/>, which keeps this framework provider-neutral
/// (no Npgsql or SqlClient reference): a unique violation is <c>409</c>; a missing required value, a value too long
/// for its column, a value a check constraint refuses, or any other value the store cannot hold (SQLSTATE class
/// <c>22</c>) is <c>400</c> — each with its own code (<see cref="ODataErrorCodes"/>). A foreign-key violation is two
/// failures with one SQLSTATE, told apart by what the failed write did — EF's own record of it
/// (<see cref="DbUpdateException.Entries"/>): removing a row others still refer to is the data's current state,
/// <c>409 ReferencedByOthers</c>; writing a reference to a row that does not exist is the request's value,
/// <c>400 ReferenceMissing</c>. A concurrency
/// conflict is <c>409 ConcurrencyConflict</c>; a serialization failure or deadlock (<c>40001</c>, <c>40P01</c>) is
/// <c>409 TransientConflict</c> — the same write sent again may succeed — also where no save wraps it: a statement run
/// without one (<c>ExecuteUpdate</c>, raw SQL) or the commit, on any request but a read's. A provider that reports no SQLSTATE is translated by a registered
/// <see cref="ISqlStateTranslator"/> (SQL Server's: <c>Iyu.Data.SqlServer</c>). Anything else — no SQLSTATE and no
/// translation, or a class not named here — stays the neutral <c>409 Conflict</c>, whose sentence names no cause. The provider's text never reaches
/// the caller. <b>A table or view the database lacks</b> — met by a read, or by a write — is none of these: it is the host's
/// setup, answered <c>500</c> with the code <see cref="DatabaseObjectMissing.Code"/>, whose message names the object only where
/// details are wanted (<see cref="IyuMainServerOptions.IncludeODataErrorDetails"/>, else the Development environment), and
/// whose provider exception is logged once per request at Error level. An application classifies what this does not by registering its own <see cref="IExceptionHandler"/>
/// before <c>AddIyuMainServer</c>: handlers are asked in registration order.
/// </para>
/// <para>
/// The titles and details are English sentences for a person; the <c>code</c> extension is the contract. An application
/// that words them itself does so in its own <see cref="IProblemDetailsWriter"/>, keyed by the code — and where the
/// sentence depends on what failed, it reads the classified exception from <see cref="ProblemDetailsContext.Exception"/>
/// (a <see cref="DbUpdateException"/>'s <see cref="DbUpdateException.Entries"/>), instead of classifying the failure a
/// second time.
/// </para>
/// <para>
/// Any other exception is left unhandled (returns <see langword="false"/>), so ASP.NET Core's <c>AddProblemDetails()</c>
/// fallback turns it into a structured — if generic — 500.
/// </para>
/// </remarks>
public sealed class IyuWriteExceptionHandler(IEnumerable<ISqlStateTranslator> translators) : IExceptionHandler
{
    private readonly ISqlStateTranslator[] _translators = translators.ToArray();
    private int _missingTranslatorReported;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var answer = exception switch
        {
            WriteRuleViolationException rule => new Answer(StatusCodes.Status422UnprocessableEntity, rule.Code,
                "The write breaks a rule of the data.", rule.Message),
            DbUpdateConcurrencyException => new Answer(StatusCodes.Status409Conflict, ODataErrorCodes.ConcurrencyConflict,
                "The data changed since it was read.",
                "The row was changed or removed after it was read. Read it again and decide whether to reapply."),
            // A table or view the database lacks — met by a read as the provider's own exception, by a write wrapped in
            // a DbUpdateException — is the host's setup, not the data's state: answered as that on either path.
            _ when DatabaseObjectMissing.Find(exception, _translators) is { } missing => MissingObjectAnswer(httpContext, exception, missing),
            DbUpdateException update => ClassifyUpdate(httpContext, update),
            // A statement run without a save, or the commit itself, fails with the provider's own exception. Only a lost
            // race is read from it: the other states need the failed rows to say what they mean. A read that lost one
            // wrote nothing, so it is not told its write collided.
            _ when !IsRead(httpContext.Request.Method) && IsTransient(SqlStateReader.Of(exception, _translators)) => Transient,
            _ => null,
        };
        if (answer is null) return false;

        httpContext.Response.StatusCode = answer.Status;
        var problemDetailsService = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            // What failed, for a writer whose sentence depends on it — the rows a removal tripped on, the rule that
            // refused. A writer decides what of it the caller sees; this framework's own write none of it.
            Exception = exception,
            ProblemDetails =
            {
                Status = answer.Status,
                Title = answer.Title,
                Detail = answer.Detail,
                Extensions = { ["code"] = answer.Code },
            },
        });
    }

    private sealed record Answer(int Status, string Code, string Title, string Detail);

    /// <summary>
    /// The answer for a database that lacks a table or view the host maps. Always written to the log, once for the request,
    /// with the provider's exception; the caller is told the object and what to do only where details are wanted — the
    /// same rule as the OData error serializer's: <see cref="IyuMainServerOptions.IncludeODataErrorDetails"/>, else the
    /// Development environment.
    /// </summary>
    private static Answer MissingObjectAnswer(HttpContext httpContext, Exception exception, DatabaseObjectMissing missing)
    {
        var services = httpContext.RequestServices;
        missing.Report(services.GetRequiredService<ILoggerFactory>().CreateLogger<IyuWriteExceptionHandler>(), exception,
            httpContext.Items);

        var includeDetails = services.GetService<IyuMainServerOptions>()?.IncludeODataErrorDetails
            ?? services.GetService<IHostEnvironment>()?.IsDevelopment() == true;
        return includeDetails
            ? new Answer(StatusCodes.Status500InternalServerError, DatabaseObjectMissing.Code,
                "The database does not have an object this host maps.", missing.Detail)
            : new Answer(StatusCodes.Status500InternalServerError, DatabaseObjectMissing.Code,
                "An error occurred while processing your request.", "An error occurred while processing your request.");
    }

    private Answer ClassifyUpdate(HttpContext httpContext, DbUpdateException update)
    {
        var sqlState = SqlStateReader.Of(update, _translators);
        // Every host has SQLite's translator, which names a missing table and no refusal.
        if (sqlState is null && _translators.All(t => t is SqliteSqlStateTranslator)) ReportMissingTranslator(httpContext, update);
        return Classify(sqlState, update);
    }

    /// <summary>
    /// Says once, in the log, that nothing in this host can tell this provider's refusals apart. Every one of them is
    /// answered as the neutral conflict, which reads like a working answer — the setup that is missing shows nowhere else.
    /// </summary>
    private void ReportMissingTranslator(HttpContext httpContext, DbUpdateException update)
    {
        Exception? current = update;
        while (current is not null and not DbException) current = current.InnerException;
        if (current is null || Interlocked.Exchange(ref _missingTranslatorReported, 1) != 0) return;

        httpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<IyuWriteExceptionHandler>().LogWarning(
            "The database provider reports no SQLSTATE ({ExceptionType}) and no ISqlStateTranslator for it is registered, so every " +
            "write it refuses is answered 409 Conflict without saying why. On SQL Server, reference Iyu.Data.SqlServer and " +
            "call AddIyuSqlServerErrors(); for another provider, register an ISqlStateTranslator. Logged once.",
            current.GetType().FullName);
    }

    private static bool IsRead(string method)
        => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private static bool IsTransient(string? sqlState) => sqlState is "40001" or "40P01";

    // Another transaction held the same rows at the same moment: neither the request nor the data is wrong, and the
    // same write sent again may go through.
    private static readonly Answer Transient = new(StatusCodes.Status409Conflict, ODataErrorCodes.TransientConflict,
        "The write collided with another at the same moment.",
        "Another write was working on the same data at the same time. Send the write again.");

    private static Answer Classify(string? sqlState, DbUpdateException update) => sqlState switch
    {
        "23505" => new(StatusCodes.Status409Conflict, ODataErrorCodes.UniqueViolation,
            "The write conflicts with the current state of the data.",
            "Another row already has a value that must be unique."),
        // One SQLSTATE, two failures. A removal among the failed entries is the row others still refer to — the data's
        // state, which clearing those references changes. Otherwise the write named a row that does not exist — the
        // request's value, which sending it again never changes. A batch that mixes both is answered as the removal.
        "23503" when update.Entries.Any(e => e.State == EntityState.Deleted) => new(StatusCodes.Status409Conflict,
            ODataErrorCodes.ReferencedByOthers,
            "The write conflicts with the current state of the data.",
            "The row is still referred to by other rows. Remove or change those references first."),
        "23503" => new(StatusCodes.Status400BadRequest, ODataErrorCodes.ReferenceMissing,
            "The write refers to a row that does not exist.",
            "A reference names a row that does not exist."),
        "23502" => new(StatusCodes.Status400BadRequest, ODataErrorCodes.RequiredValueMissing,
            "The write is missing a required value.",
            "A value the data requires is missing."),
        "22001" => new(StatusCodes.Status400BadRequest, ODataErrorCodes.ValueTooLong,
            "A value is too long.",
            "A value is longer than its field holds."),
        // A check constraint judges the row being written, not the rows already there — the request's value, which
        // sending it again never changes.
        "23514" => new(StatusCodes.Status400BadRequest, ODataErrorCodes.CheckViolation,
            "A value breaks a rule of the data.",
            "A value breaks a rule its field or row enforces."),
        // The rest of class 22 ("data exception") is a value the store cannot hold — a number past its precision, a
        // date out of range. Also the request's value.
        { Length: 5 } state when state.StartsWith("22", StringComparison.Ordinal) => new(
            StatusCodes.Status400BadRequest, ODataErrorCodes.InvalidValue,
            "A value cannot be stored.",
            "A value is outside what its field holds."),
        _ when IsTransient(sqlState) => Transient,
        // Nothing classified the refusal, so the answer claims no cause: it is not known to be the data's state.
        _ => new(StatusCodes.Status409Conflict, ODataErrorCodes.Conflict,
            "The data store refused the write.",
            "The data store refused the write for a reason this server does not classify."),
    };
}
