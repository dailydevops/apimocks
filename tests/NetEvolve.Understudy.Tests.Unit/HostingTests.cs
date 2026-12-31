namespace NetEvolve.Understudy.Tests.Unit;

using System.Threading.Tasks;

public class HostingTests
{
    private static readonly string _document = Specs.Document(
        "'/a': { 'get': { 'responses': { '200': { 'description': 'ok' } } } }"
    );

    private static Spec Orders(string? name = "Orders", string? port = null) =>
        new("orders.json", _document, name, port);

    [Test]
    public async Task File_without_spec_metadata_is_ignored()
    {
        var run = Harness.Run("Standalone", new Spec("appsettings.json", "{}", isSpec: false));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("");
        _ = await Assert.That(run.Sources).DoesNotContain("appsettings");
    }

    [Test]
    public async Task Each_definition_gets_its_own_namespace_and_port()
    {
        var run = Harness.Run("InProcess", Orders(), new Spec("payments.json", _document, "Payments", "8081"));

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains("namespace Shop.Mocks.Orders");
        _ = await Assert.That(run.Sources).Contains("namespace Shop.Mocks.Payments");
        _ = await Assert.That(run.Sources).Contains("Port = 8080;");
        _ = await Assert.That(run.Sources).Contains("Port = 8081;");
    }

    [Test]
    public async Task Name_defaults_to_the_file_name()
    {
        var run = Harness.Run("InProcess", Orders(name: null));

        _ = await Assert.That(run.Sources).Contains("namespace Shop.Mocks.orders");
    }

    [Test]
    [Arguments("")]
    [Arguments("InProcess")]
    public async Task In_process_has_no_entry_point(string hosting) =>
        _ = await Assert.That(Harness.Run(hosting, Orders()).Sources).DoesNotContain("Main(");

    [Test]
    [Arguments("Standalone", "localhost")]
    [Arguments("Container", "*")]
    public async Task Entry_point_listens_on_the_default_and_custom_ports(string hosting, string host)
    {
        var run = Harness.Run(hosting, Orders(port: "8081"));

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains($"\"http://{host}:8080\", \"http://{host}:8081\"");
        _ = await Assert.That(run.Sources).Contains("UseUnderstudy(");
    }

    [Test]
    [Arguments("Or ders")]
    [Arguments("class")]
    [Arguments("1Orders")]
    [Arguments("A; class Injected { }")]
    public async Task Invalid_name_is_an_error_and_never_emitted(string name)
    {
        var run = Harness.Run("Standalone", Orders(name));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("UST0006");
        _ = await Assert.That(run.Sources).DoesNotContain("namespace Shop.Mocks.");
        _ = await Assert.That(run.Errors).IsEqualTo("");
    }

    [Test]
    public async Task Names_differing_only_in_case_are_an_error()
    {
        var run = Harness.Run("InProcess", Orders(), new Spec("other.json", _document, "orders"));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("UST0007");
    }

    [Test]
    [Arguments("0")]
    [Arguments("65536")]
    [Arguments("-1")]
    [Arguments("8080); Injected(")]
    public async Task Invalid_port_is_an_error_and_never_emitted(string port)
    {
        var run = Harness.Run("Standalone", Orders(port: port));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("UST0008");
        _ = await Assert.That(run.Sources).DoesNotContain("Injected");
        _ = await Assert.That(run.Errors).IsEqualTo("");
    }

    [Test]
    [Arguments("my-shop.2.class", "namespace my_shop._2.@class.Orders")]
    [Arguments("", "namespace Orders")]
    public async Task Root_namespace_is_sanitized(string rootNamespace, string expected)
    {
        var run = Harness.Run("InProcess", rootNamespace, [Orders()]);

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains(expected);
    }
}
