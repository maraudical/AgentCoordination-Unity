using System;

namespace AgentCoordination
{
    /// <summary>A call meant for another project reached this Editor; nothing was done.</summary>
    public sealed class WrongProjectException : InvalidOperationException
    {
        /// <summary>The project the call was meant for.</summary>
        public string ExpectedProject { get; }
        /// <summary>The project this Editor has open.</summary>
        public string ActualProject { get; }

        public WrongProjectException(string expected, string actual)
            : base(MessageFor(expected, actual))
        {
            ExpectedProject = expected;
            ActualProject = actual;
        }

        static string MessageFor(string expected, string actual)
        {
            string main = CloneEditor.MainProjectOf(actual);
            if (main != null)
                return $"This is a Multiplayer Play Mode clone of '{main}' ('{actual}'), not the main Editor of '{expected}': the call reached the wrong Editor, so nothing was done. " +
                       "Your Unity bridge isn't pinned to the main Editor: tell the user (Preferences > AI > Coordination > Pin agents' Unity bridge), then call again.";
            return $"This Unity Editor has the project '{actual}' open, not '{expected}': the call reached the wrong Editor, so nothing was done. " +
                   "Connect your Unity bridge to the Editor of your own project and call again.";
        }
    }
}
