namespace NetEvolve.ApiMocks.Testing.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NetEvolve.ApiMocks.Runtime;

public sealed class OrdersMock : IApiMocksMock
{
    public static IReadOnlyList<MockOperation> Operations =>
        [
            new MockOperation(8081, "GET", "/orders", context =>
                MockResponse.WriteAsync(context, "list", 200, "text/plain", "spec"u8.ToArray())
            ),
        ];

    public static IEnumerable<MockScenario> CreateScenarios() => [new MockScenario("gone", false, rules =>
            {
                var builder = new RuleBuilder();
                builder.RespondRaw(410, null, "");
                rules["list"] = builder;
            })];
}
