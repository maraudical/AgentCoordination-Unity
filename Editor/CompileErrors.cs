using System.Collections.Generic;
using System.Linq;
using UnityEditor.Compilation;

namespace AgentCoordination
{
    /// <summary>
    /// The script compile errors that stand, assembly by assembly. A compile pass only rebuilds what changed, so an assembly
    /// it doesn't rebuild keeps the errors it had: Unity reports none for it, yet it still doesn't compile. (2026-12-22: a
    /// pass with nothing to rebuild, run after a failed compile, reported no errors and the status read "ok" while every
    /// session was still blocked.) An assembly's errors go once it's rebuilt cleanly.
    /// </summary>
    internal sealed class CompileErrors
    {
        readonly Dictionary<string, List<CompilerMessage>> m_ByAssembly = new Dictionary<string, List<CompilerMessage>>();

        /// <summary>Takes in what a rebuild of <paramref name="assembly"/> reported, in place of what it had.</summary>
        public void Record(string assembly, IEnumerable<CompilerMessage> messages)
        {
            var errors = messages.Where(m => m.type == CompilerMessageType.Error).ToList();
            if (errors.Count > 0)
                m_ByAssembly[assembly] = errors;
            else
                m_ByAssembly.Remove(assembly);
        }

        /// <summary>Every error that stands, in order of assembly.</summary>
        public List<CompilerMessage> All() => m_ByAssembly.OrderBy(p => p.Key).SelectMany(p => p.Value).ToList();

        /// <summary>Forgets them all: scripts loaded, so every assembly compiled.</summary>
        public void Clear() => m_ByAssembly.Clear();
    }
}
