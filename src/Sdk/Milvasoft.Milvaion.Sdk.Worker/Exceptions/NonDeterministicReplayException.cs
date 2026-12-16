namespace Milvasoft.Milvaion.Sdk.Worker.Exceptions;

/// <summary>
/// A resumed job made a durable call that does not match what it recorded before, for example a step of another name at
/// that position. The code between durable calls must take the same path on every replay: read the clock, random numbers
/// and outside data inside a step, not around it. The occurrence fails permanently, because replaying it cannot work.
/// </summary>
public sealed class NonDeterministicReplayException : PermanentJobException
{
    internal NonDeterministicReplayException(string message) : base(message)
    {
    }
}
