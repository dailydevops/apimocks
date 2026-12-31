namespace NetEvolve.ApiMocks.Runtime;

using System;
using Microsoft.AspNetCore.Http;

internal sealed record MockRule(Func<HttpContext, bool>? Predicate, TimeSpan Delay, MockReply? Reply);
