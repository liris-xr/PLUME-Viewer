using System;
using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModule : MonoBehaviour
    {
    }

    public abstract class AnalysisModuleWithResults<T> : AnalysisModule, IDisposable where T : AnalysisModuleResult
    {
        private readonly List<T> _results = new();

        /// <summary>Whether a result is being generated, over several frames.</summary>
        public bool IsGenerating { get; protected set; }

        public float GenerationProgress { get; protected set; }

        /// <summary>Hides the results shown, e.g. while another module shows its own.</summary>
        public abstract void HideResults();

        public virtual void AddResult(T result)
        {
            if (result != null && !_results.Contains(result))
                _results.Add(result);
        }

        public virtual void RemoveResult(T result)
        {
            _results.Remove(result);
        }

        public virtual int GetResultIndex(T result)
        {
            return _results.IndexOf(result);
        }

        public IEnumerable<T> GetResults()
        {
            return _results;
        }

        public int GetResultsCount()
        {
            return _results.Count;
        }

        public virtual void Dispose()
        {
        }
    }
}