namespace GridSim.Cli;

/// <summary>R1-07, R2-03: the time limits of an <c>rpc --listen</c> connection before it has presented the token. Its own
/// file, so the tests compile it in and measure against the listener's own deadline.</summary>
internal static class RpcListenLimits
{
    /// <summary>R1-07: the time a new connection has to send its first (authenticating) request.</summary>
    internal const int FirstRequestSeconds = 10;

    /// <summary>The first-request deadline of a <c>--listen</c> connection in milliseconds, absolute from the accept:
    /// <see cref="FirstRequestSeconds"/>, or the idle limit <paramref name="idleMs"/> when that is shorter (0, never idle
    /// out, leaves <see cref="FirstRequestSeconds"/>).</summary>
    internal static int FirstRequestMs(int idleMs)
        => idleMs == 0 ? FirstRequestSeconds * 1000 : Math.Min(FirstRequestSeconds * 1000, idleMs);
}
