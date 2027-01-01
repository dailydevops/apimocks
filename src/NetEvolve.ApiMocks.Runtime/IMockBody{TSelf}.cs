namespace NetEvolve.ApiMocks.Runtime;

using System;
using System.Collections.Generic;

/// <summary>A generated type which is the JSON request body of operations.</summary>
/// <typeparam name="TSelf">The type itself.</typeparam>
public interface IMockBody<TSelf>
    where TSelf : IMockBody<TSelf>
{
    /// <summary>The operations with this body, as definition and operation.</summary>
    static abstract IReadOnlyList<string> Operations { get; }

    /// <summary>Reads an accepted body.</summary>
    /// <param name="body">JSON without byte order mark.</param>
    static abstract TSelf Read(ReadOnlyMemory<byte> body);
}
