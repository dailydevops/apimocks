namespace NetEvolve.Understudy.Runtime;

using System;

/// <summary>
/// Registers a class which implements <see cref="IMockBehavior"/> and has a parameterless constructor. It always
/// applies, no scenario switches it off.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MockBehaviorAttribute : Attribute;
