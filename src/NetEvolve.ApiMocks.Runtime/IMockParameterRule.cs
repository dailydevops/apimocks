namespace NetEvolve.ApiMocks.Runtime;

using System;
using Microsoft.AspNetCore.Http;

internal interface IMockParameterRule
{
    bool HasRejections { get; }

    /// <summary>The check of one parameter, <see langword="null"/> if the rule does not concern it.</summary>
    Func<HttpContext, MockReply?>? Bind(MockBehaviorParameter concerned, MockParameter parameter);
}
