namespace Shop.Mock;

using System;
using NetEvolve.Understudy.Runtime;

/// <summary>Numeric IDs below 1 are invalid in every operation, whatever scenario is active.</summary>
[MockBehavior]
public sealed class PositiveIds : IMockBehavior
{
    public void Configure(MockBehaviorBuilder mock) =>
        mock.Parameters<long>(p => p.Name.EndsWith("id", StringComparison.OrdinalIgnoreCase))
            .RejectWhen(id => id < 1, "must be 1 or greater");
}
