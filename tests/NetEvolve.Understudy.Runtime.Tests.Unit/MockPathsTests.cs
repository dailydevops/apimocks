namespace NetEvolve.Understudy.Runtime.Tests.Unit;

using System.Threading.Tasks;

public class MockPathsTests
{
    [Test]
    [Arguments("/_mock", true)]
    [Arguments("/_MOCK/health", true)]
    [Arguments("/_mocks", false)]
    [Arguments("/v1/_mock", false)]
    public async Task IsReserved_Path_ReturnsExpected(string path, bool expected) =>
        await Assert.That(MockPaths.IsReserved(path)).IsEqualTo(expected);
}
