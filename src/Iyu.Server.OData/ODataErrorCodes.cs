namespace Iyu.Server.OData;

/// <summary>
/// The <c>error.code</c> values the OData route answers with — the refusals of
/// <see cref="IyuODataController{TRead, TWrite}"/> and the failures the host's exception handling answers
/// there — a closed set, so a caller can branch on the code instead of the message text.
/// </summary>
public static class ODataErrorCodes
{
    /// <summary><c>400</c> — the body could not be read, or a value in it fails the model's rules.</summary>
    public const string InvalidBody = "InvalidBody";

    /// <summary>
    /// <c>400</c> — a query option could not be applied: an unknown property, a malformed literal, a
    /// limit exceeded, or an <c>$expand</c> this server cannot interpret.
    /// </summary>
    public const string InvalidQuery = "InvalidQuery";

    /// <summary>
    /// <c>501</c> — the query options are valid, but the database behind the entity set cannot run what they ask for: a
    /// comparison, an order or a function its provider has no translation of. Retrying does not help; a different query does.
    /// </summary>
    public const string UnsupportedQuery = "UnsupportedQuery";

    /// <summary>
    /// <c>400</c> — the body names a property the entity set's type does not declare. Each name is a
    /// <c>details</c> entry's <c>target</c>.
    /// </summary>
    public const string UnknownProperty = "UnknownProperty";

    /// <summary><c>400</c> — every property a <c>PATCH</c> sent is one the write side does not accept.</summary>
    public const string UnwritableProperty = "UnwritableProperty";

    /// <summary><c>400</c> — a set that shares its key with another was posted to without a key.</summary>
    public const string SharedKeyRequired = "SharedKeyRequired";

    /// <summary><c>404</c> — the key names no row of the set (<c>GET</c>, <c>PATCH</c> and <c>DELETE</c> by key).</summary>
    public const string KeyNotFound = "KeyNotFound";

    /// <summary><c>405</c> — the set is registered read-only for this verb.</summary>
    public const string ReadOnlySet = "ReadOnlySet";

    /// <summary><c>409</c> — a shared-key row names a principal row that does not exist.</summary>
    public const string SharedKeyPrincipalMissing = "SharedKeyPrincipalMissing";

    /// <summary><c>409</c> — the principal already has its one shared-key row.</summary>
    public const string SharedKeyRowExists = "SharedKeyRowExists";

    /// <summary>
    /// <c>412</c> — a <c>PATCH</c> or <c>DELETE</c> sent <c>If-Match</c> with a version of the row other than
    /// the current one. Read the row again (its <c>@odata.etag</c>), and decide whether to reapply.
    /// </summary>
    public const string PreconditionFailed = "PreconditionFailed";

    /// <summary>
    /// <c>409</c> — the data store refused the write, and nothing classified why: the provider reported no
    /// standard SQLSTATE class the codes below name. Not written by the controller: it is what a failure the
    /// exception handlers answer reads as on this route.
    /// </summary>
    public const string Conflict = "Conflict";

    /// <summary><c>409</c> — the data store refused the write: another row already has the value a unique key requires (SQLSTATE <c>23505</c>).</summary>
    public const string UniqueViolation = "UniqueViolation";

    /// <summary>
    /// <c>400</c> — the data store refused the write: a reference it writes names a row that does not exist (SQLSTATE
    /// <c>23503</c>, on a write that removes nothing). The request's value is wrong; sending it again fails the same way.
    /// </summary>
    public const string ReferenceMissing = "ReferenceMissing";

    /// <summary>
    /// <c>409</c> — the data store refused the write: it removes a row other rows still refer to (SQLSTATE <c>23503</c>,
    /// on a write that removes a row). The data's state is in the way; once those references are gone the same request
    /// succeeds.
    /// </summary>
    public const string ReferencedByOthers = "ReferencedByOthers";

    /// <summary><c>400</c> — the data store refused the write: a value it requires is missing (SQLSTATE <c>23502</c>).</summary>
    public const string RequiredValueMissing = "RequiredValueMissing";

    /// <summary><c>400</c> — the data store refused the write: a value is longer than its column holds (SQLSTATE <c>22001</c>).</summary>
    public const string ValueTooLong = "ValueTooLong";

    /// <summary>
    /// <c>400</c> — the data store refused the write: a check constraint refuses a value of the row (SQLSTATE
    /// <c>23514</c>). The request's value is wrong; sending it again fails the same way.
    /// </summary>
    public const string CheckViolation = "CheckViolation";

    /// <summary>
    /// <c>400</c> — the data store refused the write: a value is outside what its column holds — a number past its
    /// precision, a date out of range (SQLSTATE class <c>22</c>, other than <c>22001</c>, which is <see cref="ValueTooLong"/>).
    /// </summary>
    public const string InvalidValue = "InvalidValue";

    /// <summary><c>409</c> — the row changed or went away between reading and saving it. Read it again and decide whether to reapply.</summary>
    public const string ConcurrencyConflict = "ConcurrencyConflict";

    /// <summary>
    /// <c>409</c> — the data store refused the write because another transaction was working on the same rows at the same
    /// time: a serialization failure (SQLSTATE <c>40001</c>; SQL Server's deadlock victim, error 1205, is named that) or a
    /// deadlock (<c>40P01</c>). Nothing about the request or the data is wrong — sending the same write again may succeed.
    /// </summary>
    public const string TransientConflict = "TransientConflict";

    /// <summary><c>401</c> — the set's policy needs an authenticated caller and the request has none.</summary>
    public const string Unauthorized = "Unauthorized";

    /// <summary><c>403</c> — the caller is authenticated, and the set's policy refuses it.</summary>
    public const string Forbidden = "Forbidden";

    /// <summary>
    /// <c>404</c> — the path names nothing this service serves (an entity set or a segment the model does not
    /// have). A key that names no row of a set that exists is <see cref="KeyNotFound"/>.
    /// </summary>
    public const string NotFound = "NotFound";

    /// <summary><c>405</c> — nothing on this path answers the verb (a <c>PUT</c> to a set, say).</summary>
    public const string MethodNotAllowed = "MethodNotAllowed";

    /// <summary>
    /// <c>500</c> — the database does not have a table or view this host maps, so the request (a read or a write) could not
    /// run: the schema was never applied to it (SQLSTATE <c>42P01</c> or <c>42S02</c>). Where details are wanted — the
    /// Development environment, or <c>IncludeODataErrorDetails</c> — <c>error.message</c> names the object and says to apply
    /// the schema; elsewhere it says nothing about the cause. Sending the request again fails the same way until the schema
    /// is applied.
    /// </summary>
    public const string DatabaseObjectMissing = Iyu.Data.DatabaseObjectMissing.Code;

    /// <summary>
    /// <c>500</c> — the request failed on the server. <c>error.innererror.traceId</c> names it in the
    /// server's logs; the body says nothing about the cause.
    /// </summary>
    public const string InternalServerError = "InternalServerError";
}
