﻿using System.Collections.Generic;
using System.IO;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleResult
    {
        /// <summary>What to know of the result before using it, e.g. that it is empty, for the user.</summary>
        public readonly List<string> Warnings = new();

        public abstract void Save(Stream outputStream);

        public abstract void Load(Stream inputStream);
    }
}