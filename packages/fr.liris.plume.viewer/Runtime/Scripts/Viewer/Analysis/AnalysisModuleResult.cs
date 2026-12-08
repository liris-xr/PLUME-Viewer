using System.Collections.Generic;
using System.IO;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleResult
    {
        /// <summary>What to know of the result before using it, e.g. that it is empty, for the user.</summary>
        public readonly List<string> Warnings = new();

        /// <summary>The <see cref="Warnings"/>, one per line, as its card and its views show them.</summary>
        public string WarningsText => string.Join("\n", Warnings);

        /// <summary>Changes whenever values are added to the result as it is generated: its views draw it again.
        /// </summary>
        public int Version { get; private set; }

        /// <summary>How much of it is generated, from 0 to 1, while it is; null once complete.</summary>
        public float? Progress { get; internal set; }

        /// <summary>The values computed, shown on the result's card with Copy and Export CSV; null for none. A result
        /// no viewport can show (see <see cref="AnalysisResultView.CanShow"/>) is its values only.</summary>
        public virtual ValueTable Table => null;

        /// <summary>Tells the views of the result that values were added to it.</summary>
        public void NotifyValuesAdded() => Version++;

        public abstract void Save(Stream outputStream);

        public abstract void Load(Stream inputStream);
    }
}
