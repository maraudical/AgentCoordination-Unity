namespace AgentCoordination
{
    /// <summary>What a turn in line is for.</summary>
    public enum TurnKind
    {
        /// <summary>The lock itself, taken by the caller once called (<see cref="PlayModeLock.TryAcquire"/>).</summary>
        ByHand,
        /// <summary>A play-mode run that starts by itself (<see cref="PlayModeLock.TryRun"/>).</summary>
        Run,
        /// <summary>A test run that starts by itself (<see cref="PlayModeLock.TryRunTests"/>).</summary>
        Tests,
        /// <summary>Importing what changed on disk and compiling it (<see cref="SharedRefresh.TryRefresh"/>).</summary>
        Refresh,
        /// <summary>
        /// A pause a person put in line (Play Mode Queue window: Pause After, Pause Next): nothing behind it goes until they
        /// unpause. Never an agent's.
        /// </summary>
        Pause
    }
}
