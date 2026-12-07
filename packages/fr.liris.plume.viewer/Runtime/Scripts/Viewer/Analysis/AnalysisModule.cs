using System;
using System.Collections;
using System.Collections.Generic;
using PLUME.UI.Element;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModule : MonoBehaviour
    {
        /// <summary>Whether the last generation finished, rather than being cancelled or failing.</summary>
        public bool LastGenerationCompleted { get; protected set; }

        /// <summary>Why the last generation did not finish, for the user, with how serious it is, or null.</summary>
        public (string Text, HelpBoxMessageType Type)? GenerationMessage { get; protected set; }

        /// <summary>Forgets <see cref="GenerationMessage"/>, e.g. once the inputs changed.</summary>
        public void ClearGenerationMessage()
        {
            GenerationMessage = null;
        }
    }

    public abstract class AnalysisModuleWithResults<T> : AnalysisModule where T : AnalysisModuleResult
    {
        public Player.Player player;

        private readonly List<T> _results = new();

        private Coroutine _generation;

        // Why the generation running did not finish, or null.
        private (string Text, HelpBoxMessageType Type)? _failure;

        /// <summary>Whether a result is being generated, over several frames.</summary>
        public bool IsGenerating { get; private set; }

        private float _generationProgress;

        public float GenerationProgress
        {
            get => _generationProgress;
            protected set
            {
                _generationProgress = value;
                if (GeneratingResult != null)
                    GeneratingResult.Progress = value;
            }
        }

        /// <summary>The result being generated, shown as it fills; null while none is.</summary>
        public T GeneratingResult { get; private set; }

        /// <summary>Raised once a generation started filling <see cref="GeneratingResult"/>, and once it ended: the
        /// result is then among the results if it completed, else discarded right after.</summary>
        public event Action GeneratingResultChanged;

        // shortcut: the results shown in the scene, for every viewport at once, by the modules whose cards have a show
        // button (Interaction, Trajectory); step 4 shows them in viewports, as views, and deletes these.

        /// <summary>Hides the results shown in the scene, e.g. while a generation replays it.</summary>
        public virtual void HideResults()
        {
        }

        /// <summary>The results shown in the scene.</summary>
        public virtual IEnumerable<T> VisibleResults => Array.Empty<T>();

        /// <summary>Shows a result in the scene, as its show button does.</summary>
        public virtual void ShowResult(T result)
        {
        }

        /// <summary>A time range for the user, e.g. "between 0:00:01.000 and 0:00:05.000".</summary>
        protected static string Between(ulong startTime, ulong endTime) =>
            $"between {TimeFieldElement.Format(startTime, true)} and {TimeFieldElement.Format(endTime, true)}";

        /// <summary>Starts a generation of the module, e.g. its GenerateHeatmap: see <see cref="RunGeneration"/>.
        /// </summary>
        public void Generate(IEnumerator generation)
        {
            if (player.GetModuleGenerating() != null)
            {
                GenerationMessage = ("Another analysis is generating. Wait for it or cancel it.",
                    HelpBoxMessageType.Info);
                return;
            }

            _generation = StartCoroutine(RunGeneration(generation));
        }

        /// <summary>Stops the generation: the viewer is left as it was before it.</summary>
        public void CancelGeneration()
        {
            if (!IsGenerating)
                return;

            if (_generation != null)
                StopCoroutine(_generation);

            _failure = ("Generation cancelled. Earlier results are unchanged.", HelpBoxMessageType.Info);
            EndGeneration(false);
        }

        /// <summary>
        /// Shows <paramref name="result"/> while the generation running fills it, as <see cref="GeneratingResult"/>:
        /// the generation hands it over with <see cref="AddResult"/> once complete, else it is discarded.
        /// </summary>
        protected void BeginResult(T result)
        {
            GeneratingResult = result;
            result.Progress = GenerationProgress;
            GeneratingResultChanged?.Invoke();
        }

        /// <summary>
        /// Ends the generation running without a result, for a reason the user can act on (e.g. no gaze samples):
        /// the generation then stops with <c>yield break</c>, and the message is shown in the module's panel.
        /// </summary>
        protected void FailGeneration(string message)
        {
            _failure = (message, HelpBoxMessageType.Error);
        }

        /// <summary>
        /// Runs a generation, however it ends: finished, failed with <see cref="FailGeneration"/>, cancelled, or
        /// failed with an unexpected exception, reported once as a warning. <see cref="OnGenerationEnded"/> then
        /// releases what it holds, once, and the generating state is left. The enumerators it yields are run here too,
        /// for their exceptions to end it the same way.
        /// </summary>
        internal IEnumerator RunGeneration(IEnumerator generation)
        {
            IsGenerating = true;
            GenerationProgress = 0;
            LastGenerationCompleted = false;
            GenerationMessage = null;
            _failure = null;

            if (player != null)
                player.SetModuleGenerating(this);

            var enumerators = new Stack<IEnumerator>();
            enumerators.Push(generation);

            while (enumerators.Count > 0)
            {
                object current;

                try
                {
                    if (!enumerators.Peek().MoveNext())
                    {
                        enumerators.Pop();
                        continue;
                    }

                    current = enumerators.Peek().Current;
                }
                catch (Exception e)
                {
                    // A bug: reported for it to be fixed, while the viewer goes on as before the generation.
                    Debug.LogWarning($"{GetType().Name}: the generation failed (internal error) and was cancelled." +
                                     $"\n{e}");
                    _failure = ("Generation failed because of an internal error. Details are in the log.",
                        HelpBoxMessageType.Error);
                    EndGeneration(false);
                    yield break;
                }

                if (current is IEnumerator nested)
                    enumerators.Push(nested);
                else
                    yield return current;
            }

            EndGeneration(_failure == null);
        }

        // Once per generation, whichever way it ended.
        private void EndGeneration(bool completed)
        {
            if (!IsGenerating)
                return;

            _generation = null;

            try
            {
                OnGenerationEnded(completed);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{GetType().Name}: releasing the generation failed (internal error).\n{e}");
            }

            IsGenerating = false;
            LastGenerationCompleted = completed;
            GenerationMessage = completed ? null : _failure;
            EndResult(completed);

            if (player == null)
                return;

            var mainContext = player.GetMainPlayerContext();
            if (mainContext != null)
                PlayerContext.Activate(mainContext);

            if (player.GetModuleGenerating() == this)
                player.SetModuleGenerating(null);
        }

        // The result generated is complete, or hidden by the viewports showing it before it is released.
        private void EndResult(bool completed)
        {
            var result = GeneratingResult;
            if (result == null)
                return;

            GeneratingResult = null;
            result.Progress = null;
            try
            {
                GeneratingResultChanged?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (!completed)
                (result as IDisposable)?.Dispose();
        }

        /// <summary>
        /// Releases what a generation holds (its replay, buffers, and the result it did not hand over), once it
        /// ended: <paramref name="completed"/> is false when it was cancelled or failed.
        /// </summary>
        protected virtual void OnGenerationEnded(bool completed)
        {
        }

        // E.g. the record unloaded or play mode stopped during a generation.
        protected virtual void OnDestroy()
        {
            CancelGeneration();
        }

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
    }
}
