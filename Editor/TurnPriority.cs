namespace AgentCoordination
{
    /// <summary>
    /// How soon something waiting in line should go: the lower the number, the sooner. First come, first served within a
    /// level. A run that's already going is never interrupted, whatever joins the line.
    /// </summary>
    public enum TurnPriority
    {
        /// <summary>Everyone is blocked: a crash, scripts that don't compile. Needs a reason.</summary>
        P0,
        /// <summary>The user is waiting on the result right now.</summary>
        P1,
        /// <summary>Normal work: trying out a fix or a feature. The default.</summary>
        P2,
        /// <summary>Long comparisons and measurements nobody is waiting on.</summary>
        P3,
        /// <summary>Whatever can wait: text and looks, checks that are only nice to have.</summary>
        P4
    }
}
