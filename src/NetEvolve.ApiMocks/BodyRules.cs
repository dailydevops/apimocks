namespace NetEvolve.ApiMocks;

/// <summary>Which body rules the code of the project writes.</summary>
/// <param name="Members">Whether <c>Members&lt;T&gt;</c> is used.</param>
/// <param name="Schemas">Whether <c>Body&lt;T&gt;</c> is used.</param>
internal sealed record BodyRules(bool Members, bool Schemas);
