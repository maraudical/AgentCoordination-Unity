namespace AgentCoordination.Multiplayer
{
    /// <summary>One of Multiplayer Play Mode's players, as <see cref="MultiplayerPlayers.List"/> gives it.</summary>
    public readonly struct MultiplayerPlayer
    {
        /// <summary>Its number in the Multiplayer Play Mode window: 1 is the main Editor, 2 to 4 are clones.</summary>
        public int Number { get; }
        public string Name { get; }
        /// <summary>True for a clone (a second Editor), false for the main Editor.</summary>
        public bool IsClone { get; }
        /// <summary>True while it's switched on (launched, or launching).</summary>
        public bool IsActive { get; }
        /// <summary>NotLaunched, Launching, Launched or UnexpectedlyStopped.</summary>
        public string State { get; }
        /// <summary>The clone's own folder (under Library/VP), once it has one; null for the main Editor.</summary>
        public string Folder { get; }
        /// <summary>The clone Editor's process id while it runs, 0 otherwise.</summary>
        public int ProcessId { get; }
        /// <summary>The session that launched it through the package, or null.</summary>
        public string Owner { get; }

        public MultiplayerPlayer(int number, string name, bool isClone, bool isActive, string state, string folder, int processId, string owner)
        {
            Number = number;
            Name = name;
            IsClone = isClone;
            IsActive = isActive;
            State = state;
            Folder = folder;
            ProcessId = processId;
            Owner = owner;
        }

        public override string ToString() =>
            $"{Number} '{Name}' ({(IsClone ? "clone" : "main Editor")}): {(IsActive ? "on" : "off")}, {State}" +
            (ProcessId > 0 ? $", process {ProcessId}" : "") + (Owner != null ? $", launched by '{Owner}'" : "");
    }
}
