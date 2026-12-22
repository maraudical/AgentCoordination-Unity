using NUnit.Framework;
using UnityEditor.Compilation;

namespace AgentCoordination.Tests
{
    public class CompileErrorsTests
    {
        const string k_Broken = "Library/Bee/artifacts/Broken.dll";
        const string k_Other = "Library/Bee/artifacts/Other.dll";

        static CompilerMessage Error(string file) => new CompilerMessage { type = CompilerMessageType.Error, file = file, line = 1, message = "error CS1513: } expected" };
        static CompilerMessage Warning(string file) => new CompilerMessage { type = CompilerMessageType.Warning, file = file, line = 1, message = "warning CS0168" };

        [Test]
        public void AnAssemblyAPassDoesntRebuildKeepsItsErrors()
        {
            var errors = new CompileErrors();
            errors.Record(k_Broken, new[] { Error("A.cs") });
            // The next pass rebuilds another assembly only: the broken one still doesn't compile.
            errors.Record(k_Other, new CompilerMessage[0]);
            Assert.That(errors.All(), Has.Count.EqualTo(1));
        }

        [Test]
        public void APassThatRebuildsNothingKeepsEveryError()
        {
            var errors = new CompileErrors();
            errors.Record(k_Broken, new[] { Error("A.cs"), Error("A.cs") });
            Assert.That(errors.All(), Has.Count.EqualTo(2));
        }

        [Test]
        public void AnAssemblyRebuiltCleanlyLosesItsErrors()
        {
            var errors = new CompileErrors();
            errors.Record(k_Broken, new[] { Error("A.cs") });
            errors.Record(k_Other, new[] { Error("B.cs") });
            errors.Record(k_Broken, new[] { Warning("A.cs") });
            Assert.That(errors.All(), Has.Count.EqualTo(1));
            Assert.That(errors.All()[0].file, Is.EqualTo("B.cs"));
        }

        [Test]
        public void ARebuildReplacesAnAssemblysErrors()
        {
            var errors = new CompileErrors();
            errors.Record(k_Broken, new[] { Error("A.cs"), Error("A.cs") });
            errors.Record(k_Broken, new[] { Error("C.cs") });
            Assert.That(errors.All(), Has.Count.EqualTo(1));
            Assert.That(errors.All()[0].file, Is.EqualTo("C.cs"));
        }

        [Test]
        public void WarningsAreNotErrors()
        {
            var errors = new CompileErrors();
            errors.Record(k_Broken, new[] { Warning("A.cs") });
            Assert.That(errors.All(), Is.Empty);
        }
    }
}
