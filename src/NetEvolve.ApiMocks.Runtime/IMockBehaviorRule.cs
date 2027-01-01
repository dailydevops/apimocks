namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

internal interface IMockBehaviorRule
{
    bool HasRejections { get; }

    /// <summary>What the rule looks for, to name it if it matches nothing.</summary>
    string Target { get; }

    /// <summary>The checks of one operation.</summary>
    /// <param name="name">Definition and operation.</param>
    /// <param name="operation">The operation.</param>
    IEnumerable<Func<HttpContext, MockReply?>> Bind(string name, MockOperation operation);
}
