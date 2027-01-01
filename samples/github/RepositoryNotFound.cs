namespace GitHub.Mock;

using global::GitHub.Mock.Rest;
using NetEvolve.ApiMocks.Runtime;

/// <summary>The repository <c>octocat/missing</c> does not exist.</summary>
[MockScenario("repository-not-found")]
public sealed class RepositoryNotFound : IRestScenario
{
    public void Configure(RestScenarioBuilder mock) =>
        mock.ReposGet.When(r => r.Repo == "missing").Respond404(new BasicError { Message = "Not Found" });
}
