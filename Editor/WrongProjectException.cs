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
            : base($"This Unity Editor has the project '{actual}' open, not '{expected}': the call reached the wrong Editor, so nothing was done. " +
                   "Connect your Unity bridge to the Editor of your own project and call again.")
        {
            ExpectedProject = expected;
            ActualProject = actual;
        }
    }
}
