namespace NetEvolve.Understudy.Runtime;

using Microsoft.AspNetCore.Http;

/// <summary>One operation of a mocked API.</summary>
/// <param name="Port">Port of the definition, compared with the local port of the connection.</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">ASP.NET Core route pattern including the base path, starting with <c>/</c>.</param>
/// <param name="Handler">Writes the response.</param>
public readonly record struct MockOperation(int Port, string Method, string Path, RequestDelegate Handler);
