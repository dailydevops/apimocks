namespace NetEvolve.ApiMocks;

/// <summary>A gap or error found in a definition.</summary>
/// <param name="Id">One of the constants of this type.</param>
/// <param name="Pointer">JSON pointer into the definition, <c>#</c> for the whole document.</param>
/// <param name="Message">What is wrong or ignored.</param>
internal sealed record ApiDiagnostic(string Id, string Pointer, string Message)
{
    public const string Invalid = "NAM0001";
    public const string ExternalReference = "NAM0002";
    public const string Unsupported = "NAM0003";
    public const string SecurityNotEvaluated = "NAM0004";
    public const string UnsupportedVersion = "NAM0005";
    public const string ReservedPath = "NAM0009";
    public const string ContradictingExample = "NAM0013";
    public const string UncheckedConstraints = "NAM0015";

    public static bool IsError(string id) => id is Invalid or ExternalReference or UnsupportedVersion or ReservedPath;
}
