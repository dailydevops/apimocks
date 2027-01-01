namespace GitHub.Mock;

using System;
using NetEvolve.ApiMocks.Runtime;

/// <summary>Numeric IDs below 1 are invalid in every operation, whatever scenario is active.</summary>
public sealed class PositiveIds : IMockBehavior
{
    public void Configure(MockBehaviorBuilder mock) =>
        mock.Parameters<long>(p => p.Name.EndsWith("_id", StringComparison.Ordinal))
            .RejectWhen(id => id < 1, "must be 1 or greater");
}
