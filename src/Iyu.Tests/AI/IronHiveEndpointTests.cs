using Iyu.AI;
using Iyu.AI.IronHive;
using IronProw.IronHive;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using static Iyu.Tests.UBoard.ScriptedModelService;

namespace Iyu.Tests.AI;

/// <summary>
/// A second connection beside the host's own, whose endpoint is read when the call is made: what an administrator enters takes effect
/// on the next call, the two connections never stand in for each other, and an address that would send the key in clear is refused.
/// </summary>
public sealed class IronHiveEndpointTests
{
    private sealed class Held
    {
        public IronHiveEndpoint? Endpoint { get; set; }
        public int Reads { get; set; }
    }

    private sealed class HeldSource(Held held) : IIronHiveEndpointSource
    {
        public ValueTask<IronHiveEndpoint?> CurrentAsync(CancellationToken cancellationToken)
        {
            held.Reads++;
            return ValueTask.FromResult(held.Endpoint);
        }
    }

    private static ServiceProvider Host(Held held, Action<IronHiveEndpointOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(held);
        services.AddIyuAI().UseScripted(_ => "host's own model");
        services.AddIyuAI("external", o => o.MaxOutputTokens = 77).UseIronHiveEndpoint<HeldSource>(configure);
        return services.BuildServiceProvider();
    }

    private static IChatClient External(IServiceProvider sp) => sp.GetRequiredKeyedService<IChatClient>(IyuAI.KeyFor("external"));

    private static IronHiveEndpoint Custom(string baseUrl, string key, string model = "m") =>
        new(new ByoEndpoint(ByoPresets.Custom.Id, baseUrl, key), model);

    [Fact]
    public async Task A_named_connection_runs_under_its_own_policy_and_neither_connection_stands_in_for_the_other()
    {
        await using var model = await StartAsync();
        model.Script(Reply.Say("from outside"));
        var held = new Held { Endpoint = Custom(model.BaseUrl, "sk-admin", "admin-model") };
        using var sp = Host(held);

        var outside = await External(sp).GetStreamingResponseAsync("q").ToChatResponseAsync();
        var own = await sp.GetRequiredKeyedService<IChatClient>(IyuAI.ServiceKey).GetResponseAsync("q");

        Assert.Equal("from outside", outside.Text);
        Assert.Equal("host's own model", own.Text);
        Assert.Equal("host's own model", (await sp.GetRequiredService<IChatClient>().GetResponseAsync("q")).Text); // the unkeyed alias is the host's own
        var asked = Assert.Single(model.Requests);
        Assert.Equal("admin-model", (string?)asked.Body!["model"]);
        Assert.Equal("Bearer sk-admin", asked.Headers["authorization"]);
        Assert.Equal("Iyu.AI.IronHive", asked.Headers["user-agent"]);
        Assert.Contains("77", asked.Body.ToJsonString());
    }

    [Fact]
    public async Task What_the_administrator_changes_takes_effect_on_the_next_call_and_an_unchanged_endpoint_is_read_again_every_call()
    {
        await using var first = await StartAsync();
        await using var second = await StartAsync();
        first.Script(Reply.Say("one"), Reply.Say("two"));
        second.Script(Reply.Say("three"));
        var held = new Held { Endpoint = Custom(first.BaseUrl, "sk-1") };
        using var sp = Host(held);

        await External(sp).GetStreamingResponseAsync("a").ToChatResponseAsync();
        held.Endpoint = Custom(first.BaseUrl, "sk-1"); // read again from storage: equal values, new instances
        await External(sp).GetStreamingResponseAsync("b").ToChatResponseAsync();
        held.Endpoint = Custom(second.BaseUrl, "sk-2");
        var third = await External(sp).GetStreamingResponseAsync("c").ToChatResponseAsync();

        Assert.Equal("three", third.Text);
        Assert.Equal(3, held.Reads);
        Assert.Equal(2, External(sp).GetService<IronHiveEndpointChatClient>()!.Gateways); // the unchanged endpoint reused its gateway
        Assert.Equal(2, first.Requests.Count);
        Assert.Equal("Bearer sk-2", Assert.Single(second.Requests).Headers["authorization"]);
    }

    [Fact]
    public async Task With_no_endpoint_set_the_call_is_refused_as_not_configured_with_its_purpose_and_nothing_is_sent()
    {
        using var sp = Host(new Held());

        var refused = await Assert.ThrowsAsync<AIAnswerException>(() => External(sp).GetResponseAsync("q", new ChatOptions().WithPurpose("external")));

        Assert.Equal((AIAnswerException.NotConfigured, "external"), (refused.Code, refused.Purpose));
    }

    [Theory]
    [InlineData("http://models.example.test/v1")]       // the key would cross the network in clear
    [InlineData("https://user:pw@models.example.test/v1")]
    [InlineData("https://models.example.test/v1?key=x")]
    public async Task An_address_that_would_give_the_key_away_is_refused_before_anything_is_sent_and_the_message_names_neither(string address)
    {
        using var sp = Host(new Held { Endpoint = Custom(address, "sk-secret") });

        var refused = await Assert.ThrowsAsync<AIAnswerException>(() => External(sp).GetResponseAsync("q"));

        Assert.Equal(AIAnswerException.NotConfigured, refused.Code);
        Assert.DoesNotContain("models.example.test", refused.Message);
        Assert.DoesNotContain("sk-secret", refused.Message);
    }

    [Fact]
    public void The_address_rule_lets_https_this_machine_and_hosts_the_connection_names_through()
    {
        var options = new IronHiveEndpointOptions();
        options.AllowHttpHosts.Add("gpu.lan");

        Assert.Null(options.Check(Custom("https://models.example.test/v1", "k")));
        Assert.Null(options.Check(Custom("http://127.0.0.1:8080/v1", "k")));
        Assert.Null(options.Check(Custom("http://gpu.lan/v1", "k")));
        Assert.NotNull(options.Check(Custom("http://other.lan/v1", "k")));
        Assert.Null(options.Check(new IronHiveEndpoint(new ByoEndpoint(ByoPresets.OpenAI.Id, null, "sk"), "m"))); // the provider's own address
        Assert.NotNull(options.Check(new IronHiveEndpoint(new ByoEndpoint(ByoPresets.OpenAI.Id, null, null), "m"))); // the preset needs a key
        Assert.NotNull(options.Check(Custom("https://models.example.test/v1", "k", model: " ")));
    }

    [Fact]
    public async Task The_probe_applies_the_address_rule_before_it_contacts_anything()
    {
        var result = await new IronHiveEndpointOptions().ProbeAsync(Custom("http://models.example.test/v1", "sk"));

        Assert.False(result.Ok);
        Assert.Equal(ByoProbeFailure.Invalid, result.Failure);
    }

    [Fact]
    public void A_named_connection_with_no_provider_stops_the_host_naming_the_connection()
    {
        var services = new ServiceCollection();
        services.AddIyuAI("external");
        using var sp = services.BuildServiceProvider();

        var failed = Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptionsMonitor<IyuAIOptions>>().Get("external"));
        Assert.Contains("AddIyuAI(\"external\")", failed.Message);
        Assert.Null(sp.GetService<IChatClient>()); // a named connection is no stand-in for the host's own
    }
}
