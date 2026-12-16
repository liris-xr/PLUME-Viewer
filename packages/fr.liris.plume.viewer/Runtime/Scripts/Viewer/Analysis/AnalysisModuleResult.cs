using System;
using System.Collections.Generic;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleResult
    {
        private readonly List<string> _warnings = new();

        /// <summary>The time range analysed, set as its generation starts.</summary>
        public TimeRange TimeRange { get; internal set; }

        /// <summary>What to know of the result before using it, e.g. why it is empty, for the user: told by its
        /// analysis as it generates, and shown by its card, its views and the files exported of it.</summary>
        public IReadOnlyList<string> Warnings => _warnings;

        /// <summary>The <see cref="Warnings"/>, one per line.</summary>
        public string WarningsText => string.Join("\n", _warnings);

        /// <summary>Changes whenever values are added to the result as it is generated: its views draw it again.
        /// </summary>
        public int Version { get; private set; }

        /// <summary>How much of it is generated, from 0 to 1, while it is; null once complete.</summary>
        public float? Progress { get; internal set; }

        /// <summary>The values computed, shown on the result's card with Copy and Export CSV; null for none. A result
        /// no viewport can show (see <see cref="AnalysisResultView.CanShow"/>) is its values only.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object, as the card names it.</param>
        public virtual ValueTable TableOf(Func<Guid, string> nameOf) => null;

        /// <summary>Whether it was generated without any value, e.g. no heat anywhere: it is kept, with a warning of
        /// its analysis.</summary>
        public virtual bool IsEmpty => false;

        /// <summary>Adds to its <see cref="Warnings"/>, as its analysis generates it: shown on its card.</summary>
        public void Warn(string warning) => _warnings.Add(warning);

        /// <summary>The copy of the parameters it was generated with, set by the viewer as its generation ends; its
        /// card is built from them.</summary>
        internal AnalysisParameters GeneratedWith { get; set; }

        /// <summary>Tells the views of the result that values were added to it.</summary>
        internal void NotifyValuesAdded() => Version++;
    }
}
