namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Threading.Tasks;

public class EqualityTests
{
    private const string Schemas =
        "'Order': { 'type': 'object', 'required': [ 'id' ], 'properties': { 'id': { 'type': 'string', 'enum': [ 'a' ] } } }";

    private const string Paths =
        "'/orders': { 'get': { 'parameters': [ { 'name': 'q', 'in': 'query', 'schema': { 'type': 'string' } } ],"
        + " 'responses': { '200': { 'description': 'ok', 'content': { 'application/json': { 'example': [ 1 ] } } } } } }";

    [Test]
    public async Task Same_definition_loaded_twice_is_equal()
    {
        var first = Specs.Load(Paths, Schemas);
        var second = Specs.Load(Paths, Schemas);

        _ = await Assert.That(first.Operations.Count).IsEqualTo(1);
        _ = await Assert.That(first).IsNotSameReferenceAs(second);
        _ = await Assert.That(first.Equals(second)).IsTrue();
        _ = await Assert.That(first.GetHashCode()).IsEqualTo(second.GetHashCode());
    }

    [Test]
    [Arguments("'q'", "'r'")]
    [Arguments("[ 1 ]", "[ 2 ]")]
    [Arguments("'a' ]", "'b' ]")]
    [Arguments("[ 'id' ]", "[ 'no' ]")]
    [Arguments("'200'", "'201'")]
    public async Task Change_deep_inside_a_collection_is_detected(string before, string after)
    {
        var original = Specs.Load(Paths, Schemas);
        var changed = Specs.Load(
            Paths.Replace(before, after, StringComparison.Ordinal),
            Schemas.Replace(before, after, StringComparison.Ordinal)
        );

        _ = await Assert.That(changed.Equals(original)).IsFalse();
    }
}
