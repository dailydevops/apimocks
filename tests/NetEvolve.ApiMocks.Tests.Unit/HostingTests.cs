namespace NetEvolve.ApiMocks.Tests.Unit;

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
    [Arguments("'type': 'boolean', 'enum': [true]")]
    [Arguments("'type': 'array', 'items': { 'type': 'number', 'enum': [1.5] }")]
    public async Task Unsupported_enum_of_a_parameter_is_reported(string schema)
    {
        var document =
            "{ 'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' }, 'paths': { '/a': { 'get': { "
            + $"'parameters': [ {{ 'name': 'p', 'in': 'query', 'schema': {{ {schema} }} }} ], "
            + "'responses': { '200': { 'description': 'ok' } } } } } }";

        var run = Harness.Run("InProcess", new Spec("a.json", Specs.Json(document)));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0003");
    }

    [Test]
    public async Task Identical_response_bodies_are_emitted_once()
    {
        const string ok =
            "'responses': { '200': { 'description': 'ok', 'content': { 'application/json': "
            + "{ 'example': 'shared' } } } }";
        var document =
            "{ 'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' }, 'paths': { "
            + $"'/a': {{ 'get': {{ {ok} }} }}, '/b': {{ 'get': {{ {ok} }} }} }} }}";

        var run = Harness.Run("InProcess", new Spec("a.json", Specs.Json(document)));

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains("byte[] Body0 =");
        _ = await Assert.That(run.Sources).DoesNotContain("byte[] Body1 =");
        _ = await Assert.That(run.Sources).Contains("\"application/json\", Body0);");
    }

    [Test]
    [Arguments("")]
    [Arguments("InProcess")]
    public async Task In_process_has_no_entry_point(string hosting) =>
        _ = await Assert.That(Harness.Run(hosting, Orders()).Sources).DoesNotContain("Main(");

    [Test]
    [Arguments("Standalone", "", "localhost")]
    [Arguments("Container", "$", "{host}")]
    public async Task Entry_point_listens_on_the_default_and_custom_ports(string hosting, string prefix, string host)
    {
        var run = Harness.Run(hosting, Orders(port: "8081"));

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains($"{prefix}\"http://{host}:8080\", {prefix}\"http://{host}:8081\"");
        _ = await Assert.That(run.Sources).Contains("UseApiMocks(");
    }

    [Test]
    [Arguments("Standalone", "", "localhost")]
    [Arguments("Container", "$", "{host}")]
    public async Task With_https_every_port_serves_https_only(string hosting, string prefix, string host)
    {
        var run = Harness.Run(hosting, "Shop.Mocks", [Orders(port: "8081")], https: "true");

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert
            .That(run.Sources)
            .Contains($"{prefix}\"https://{host}:8080\", {prefix}\"https://{host}:8081\"");
        _ = await Assert.That(run.Sources).DoesNotContain("http://");
        _ = await Assert.That(run.Sources).Contains("UseKestrelHttpsConfiguration(builder.WebHost)");
        _ = await Assert.That(run.Sources).Contains("GetSection(\"Kestrel:Endpoints\")");
        _ = await Assert.That(run.Sources).Contains("Kestrel__Certificates__Default__Path");
        _ = await Assert.That(run.Sources).Contains("dotnet dev-certs https");
    }

    [Test]
    [Arguments("")]
    [Arguments("false")]
    public async Task Without_the_https_setting_the_mock_serves_http(string https)
    {
        var run = Harness.Run("Standalone", "Shop.Mocks", [Orders()], https);

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert.That(run.Sources).Contains("\"http://localhost:8080\"");
        _ = await Assert.That(run.Sources).DoesNotContain("Https");
    }

    [Test]
    public async Task Container_host_listens_on_all_interfaces_only_in_a_container_or_on_opt_in()
    {
        var run = Harness.Run("Container", Orders());

        _ = await Assert.That(run.Errors).IsEqualTo("");
        _ = await Assert
            .That(run.Sources)
            .Contains("GetEnvironmentVariable(\"DOTNET_RUNNING_IN_CONTAINER\") == \"true\"");
        _ = await Assert.That(run.Sources).Contains("builder.Configuration[\"Mock:ListenAny\"] == \"true\"");
        _ = await Assert.That(run.Sources).Contains(": \"localhost\";");
    }

    [Test]
    [Arguments("Or ders")]
    [Arguments("class")]
    [Arguments("1Orders")]
    [Arguments("A; class Injected { }")]
    public async Task Invalid_name_is_an_error_and_never_emitted(string name)
    {
        var run = Harness.Run("Standalone", Orders(name));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0006");
        _ = await Assert.That(run.Sources).DoesNotContain("namespace Shop.Mocks.");
        _ = await Assert.That(run.Errors).IsEqualTo("");
    }

    [Test]
    public async Task Names_differing_only_in_case_are_an_error()
    {
        var run = Harness.Run("InProcess", Orders(), new Spec("other.json", _document, "orders"));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0007");
    }

    [Test]
    [Arguments("0")]
    [Arguments("65536")]
    [Arguments("-1")]
    [Arguments("8080); Injected(")]
    public async Task Invalid_port_is_an_error_and_never_emitted(string port)
    {
        var run = Harness.Run("Standalone", Orders(port: port));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0008");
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
