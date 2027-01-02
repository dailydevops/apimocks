namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public class ConflictTests
{
    private static string Operation(string path, string method = "get") =>
        $"'{path}': {{ '{method}': {{ 'responses': {{ '200': {{ 'description': 'ok' }} }} }} }}";

    private static string Document(string path, string method = "get", string basePath = "") =>
        Specs.Document(
            Operation(path, method),
            extra: basePath.Length == 0 ? "" : $"'servers': [ {{ 'url': '{basePath}' }} ],"
        );

    private static Spec Orders(string document, string? port = null) => new("orders.json", document, "Orders", port);

    private static Spec Payments(string document, string? port = null) =>
        new("payments.json", document, "Payments", port);

    [Test]
    [Arguments("/orders", "/orders")]
    [Arguments("/orders", "/Orders")]
    [Arguments("/orders", "/orders/")]
    [Arguments("/", "/")]
    [Arguments("/orders/{id}", "/orders/{orderId}")]
    [Arguments("/orders/{id}", "/orders/search")]
    [Arguments("/{kind}/search", "/orders/{id}")]
    [Arguments("/files/{name}.json", "/files/report.json")]
    [Arguments("/files/v-{x}", "/files/{y}.json")]
    [Arguments("/files/{a}-{b}", "/files/{c}")]
    [Arguments("/files/{a}-{b}-{c}", "/files/1-2-3")]
    public async Task Overlapping_paths_of_two_definitions_are_an_error(string first, string second)
    {
        var run = Harness.Run("InProcess", Orders(Document(first)), Payments(Document(second)));
        var reversed = Harness.Run("InProcess", Orders(Document(second)), Payments(Document(first)));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("NAM0010");
        _ = await Assert.That(reversed.Diagnostics).IsEqualTo("NAM0010");
    }

    [Test]
    [Arguments("/orders", "/payments")]
    [Arguments("/orders", "/orders/{id}")]
    [Arguments("/orders/search", "/orders/export")]
    [Arguments("/files/{name}.json", "/files/report.csv")]
    [Arguments("/files/a-{x}", "/files/b-{x}")]
    [Arguments("/files/{x}.json", "/files/{x}.csv")]
    [Arguments("/files/{x}.json", "/files/.json")]
    [Arguments("/files/{a}-{b}-{c}", "/files/1-2")]
    [Arguments("/files/{a}-{b}-{c}", "/files/x-")]
    [Arguments("/files/{a}-{b}", "/files/1-")]
    public async Task Separate_paths_of_two_definitions_build(string first, string second)
    {
        var run = Harness.Run("InProcess", Orders(Document(first)), Payments(Document(second)));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("");
        _ = await Assert.That(run.Errors).IsEqualTo("");
    }

    [Test]
    [Arguments("/x/{p}", "/x/{a}/{b}", "NAM0010")]
    [Arguments("/x/{p}/raw", "/x/a/b/raw", "NAM0010")]
    [Arguments("/x/{p}", "/x", "")]
    [Arguments("/x/{p}", "/y/a/b", "")]
    [Arguments("/x/{p}/raw", "/x/a/b/edit", "")]
    public async Task Several_segments_overlap_longer_paths(string marked, string other, string expected)
    {
        var document = Specs.Document(
            $"'{marked}': {{ 'get': {{ 'parameters': [ {{ 'name': 'p', 'in': 'path', 'required': true,"
                + " 'x-multi-segment': true, 'schema': { 'type': 'string' } } ],"
                + " 'responses': { '200': { 'description': 'ok' } } } }"
        );

        var run = Harness.Run("InProcess", Orders(document), Payments(Document(other)));
        var reversed = Harness.Run("InProcess", Orders(Document(other)), Payments(document));

        _ = await Assert.That(run.Diagnostics).IsEqualTo(expected);
        _ = await Assert.That(reversed.Diagnostics).IsEqualTo(expected);
    }

    [Test]
    public async Task Other_method_is_no_conflict()
    {
        var run = Harness.Run("InProcess", Orders(Document("/a")), Payments(Document("/a", "post")));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("");
    }

    [Test]
    [Arguments("/v1", "/v2", "")]
    [Arguments("/v1", "", "NAM0010")]
    public async Task Base_path_is_part_of_the_path(string first, string second, string expected)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        var path = second.Length == 0 ? "/v1/a" : "/a";
        var run = Harness.Run(
            "InProcess",
            Orders(Document("/a", basePath: first)),
            Payments(Document(path, basePath: second))
        );

        _ = await Assert.That(run.Diagnostics).IsEqualTo(expected);
    }

    [Test]
    [Arguments(null, "8081", "")]
    [Arguments("8081", "8082", "")]
    [Arguments("8081", "8081", "NAM0010")]
    [Arguments(null, "8080", "NAM0010")]
    public async Task Only_definitions_on_the_same_port_conflict(string? first, string? second, string expected)
    {
        var run = Harness.Run("InProcess", Orders(Document("/a"), first), Payments(Document("/a"), second));

        _ = await Assert.That(run.Diagnostics).IsEqualTo(expected);
    }

    [Test]
    public async Task Overlaps_within_one_definition_are_legal()
    {
        var document = Specs.Document(Operation("/orders/{id}") + "," + Operation("/orders/search"));

        var run = Harness.Run("InProcess", Orders(document), Payments(Document("/payments")));

        _ = await Assert.That(run.Diagnostics).IsEqualTo("");
        _ = await Assert.That(run.Errors).IsEqualTo("");
    }

    [Test]
    public async Task Error_names_both_locations(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = Harness
            .Driver([Orders(Document("/orders/{id}")), Payments(Document("/orders/search"))])
            .RunGenerators(Harness.Compilation, cancellationToken: cancellationToken)
            .GetRunResult();

        _ = await Assert
            .That(result.Diagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo(
                "'payments.json' (Payments) at #/paths/~1orders~1search/get and 'orders.json' (Orders) at "
                    + "#/paths/~1orders~1{id}/get both answer GET requests on port 8080; set another 'Port' on one "
                    + "ApiMocksSpec item"
            );
    }
}
