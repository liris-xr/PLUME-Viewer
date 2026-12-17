using System;
using System.Linq;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>Where the last generation of an analysis is, as its panel shows it.</summary>
    public enum AnalysisStatus
    {
        Idle,
        Generating,
        Done,
        Failed,
        Cancelled
    }

    /// <summary>
    /// An analysis of the viewer, a plain class declared in one place: its <see cref="Title"/>, its parameters and the
    /// result it returns. It computes: <see cref="Generate"/> returns a finished result from a copy of the
    /// parameters. The viewer does the rest: it finds every public one in the assemblies loaded, the viewer's and its
    /// addons' (see <see cref="AnalysisPanels"/>), creates it once the main window opens and gives it a panel kind, a Window
    /// menu entry, and a panel with a field per parameter, Generate, the progress and Cancel, then a card per result
    /// built from the parameters it was generated with. It runs each generation, filling the state of the run around
    /// it (<see cref="Status"/>, <see cref="Progress"/>, <see cref="Error"/>), one at a time, and draws the result
    /// once <see cref="Generate"/> returns it.
    /// </summary>
    /// <typeparam name="TParameters">The parameters of a generation: the panel's fields (see
    /// <see cref="AnalysisParameters"/>).</typeparam>
    /// <typeparam name="TResult">The results it generates.</typeparam>
    public abstract class Analysis<TParameters, TResult> : IPanelAnalysis
        where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
    {
        // The player of the record analysed, set as its panel is created.
        internal Player.Player player;

        // What the generation running asks of the record, which cancelling it stops.
        private RecordQueries _running;

        // For tests: what the generation running awaits the viewer's frames through.
        internal RecordQueries Running => _running;

        /// <summary>Its name, that of its panel and of its Window menu entry, which saved layouts know it by.</summary>
        public abstract string Title { get; }

        /// <summary>Where its last generation is: generating, done, failed (see <see cref="Error"/>) or cancelled;
        /// idle once the inputs changed since.</summary>
        public AnalysisStatus Status { get; private set; }

        /// <summary>How much of the generation running is done, from 0 to 1.</summary>
        public float Progress { get; internal set; }

        /// <summary>Why the last generation failed, for the user, or null.</summary>
        public string Error { get; private set; }

        /// <summary>Raised once a generation started: its viewports show its progress.</summary>
        internal event Action Started;

        /// <summary>Raised once a generation completed, with its result: added to its
        /// <see cref="AnalysisResults{TParameters,TResult}"/> and drawn.</summary>
        internal event Action<TResult> Generated;

        /// <summary>Raised once a generation ended without a result: failed (see <see cref="Error"/>) or cancelled.
        /// </summary>
        internal event Action Discarded;

        /// <summary>The record analysed: that of the generation running, else the record loaded; null while none is.
        /// </summary>
        protected Record Record => _running?.Record ?? player?.Record;

        /// <summary>
        /// Generates a finished result with these parameters, e.g. by replaying the frames of <see cref="Record"/>
        /// (see <see cref="Viewer.Record.ReplayFramesAsync"/>): warn of what to know with
        /// <see cref="AnalysisResult.Warn"/>, fail with an <see cref="AddonException"/>. The viewer calls it with a
        /// copy of the panel's parameters, their time range filled, and draws the result once it returns.
        /// </summary>
        public abstract Task<TResult> Generate(TParameters parameters);

        /// <summary>Warns of a result left empty, e.g. "No heat on any receiver.": it is kept with the warning, on its
        /// card and in its viewports.</summary>
        protected virtual string EmptyWarning(TParameters parameters) => "Nothing found in this time range.";

        /// <summary>Adds rows to the card of a result besides the automatic ones (its source, parameters, time range
        /// and warnings), e.g. <c>card.AddRow("Peak", $"{result.Duration.Max():0.##} s")</c>.</summary>
        protected internal virtual void Describe(TResult result, ResultCard card)
        {
        }

        /// <summary>
        /// Sets up what its parameters' fields can't do alone, once the record is loaded, e.g. fields shared with a
        /// visualizer, or a control of its own placed by its layout: each field is named after its parameter.
        /// </summary>
        protected internal virtual void SetUpOptions(VisualElement options)
        {
        }

        /// <summary>Updates its options every fixed frame once the record is loaded, after Generate is enabled or not,
        /// e.g. a field telling what the time range holds, or the parameters a control of its own sets.</summary>
        /// <param name="parameters">Those the panel's fields are set to.</param>
        protected internal virtual void RefreshOptions(TParameters parameters)
        {
        }

        /// <summary>Adds to the notes of a result's card what only this analysis tells, before its warnings.</summary>
        protected internal virtual void AddNotes(VisualElement notes, TResult result)
        {
        }

        /// <summary>
        /// Generates as the viewer does, with these parameters, a copy the panel's fields no longer change, the state
        /// of the run filled around <see cref="Generate"/>, however it ends: done, failed with an
        /// <see cref="AddonException"/>, cancelled (see <see cref="CancelGeneration"/>), or failed with an unexpected
        /// exception, reported once as a warning. Their time range is filled if left empty, and the
        /// inputs checked again first, as they may have changed since Generate was offered, a required object absent
        /// from the record or the time range failing it. The result is added once done, else discarded.
        /// </summary>
        internal async Task Run(TParameters parameters, RecordQueries queries)
        {
            Status = AnalysisStatus.Generating;
            Progress = 0;
            Error = null;
            _running = queries;
            if (player != null)
                player.IsAnalysisGenerating = true;
            Started?.Invoke();

            TResult result = null;
            // None for a generation that replays nothing, e.g. one computing from its parameters only.
            var record = queries.Record;
            try
            {
                if (record != null)
                    parameters.FillEmpty(record);
                if ((parameters.MissingInput() ??
                     (record != null ? parameters.AbsentObject(record, queries.TimeRange) : null)) is { } missing)
                    throw new AddonException(missing);

                if (record != null)
                    record.Generation = queries;
                parameters.ServeGaze();
                var generating = Generate(parameters);
                if (!generating.IsCompleted)
                    ResumeEveryFrame(generating).Forget();

                result = await generating ??
                         throw new InvalidOperationException($"{GetType().Name}.Generate returned no result.");
                // Any analysis of gaze fails without a usable sample, its result telling the gaze left out otherwise.
                if (parameters.GazeSources.Select(gaze => gaze.Unusable(queries.TimeRange))
                        .FirstOrDefault(unusable => unusable != null) is { } noGaze)
                    throw new AddonException(noGaze);
                result.Complete(queries.TimeRange, parameters);
                if (result.IsEmpty)
                    result.Warn(EmptyWarning(parameters));
                Status = AnalysisStatus.Done;
            }
            catch (OperationCanceledException)
            {
                Status = AnalysisStatus.Cancelled;
            }
            catch (AddonException failure)
            {
                Status = AnalysisStatus.Failed;
                Error = failure.Message;
            }
            catch (Exception e)
            {
                // A bug: reported for it to be fixed, while the viewer goes on as before the generation.
                Debug.LogWarning($"{GetType().Name}: the generation failed (internal error) and was cancelled.\n{e}");
                Status = AnalysisStatus.Failed;
                Error = "Generation failed because of an internal error. Details are in the log.";
            }
            finally
            {
                if (record != null)
                    record.Generation = null;
            }

            End(queries, result);
        }

        /// <summary>Goes on with the generation running, at the next frame of the viewer: see
        /// <see cref="RecordQueries.Resume"/>.</summary>
        internal void Resume() => _running?.Resume();

        /// <summary>Stops the generation running: the viewer is left as it was before it.</summary>
        public void CancelGeneration() => _running?.Cancel();

        /// <summary>Forgets how the last generation ended, e.g. once the inputs changed.</summary>
        internal void ClearGenerationMessage()
        {
            if (Status == AnalysisStatus.Generating)
                return;

            Status = AnalysisStatus.Idle;
            Error = null;
        }

        // Once per frame of the viewer, until the generation ends.
        private async UniTaskVoid ResumeEveryFrame(Task generating)
        {
            await UniTask.Yield();
            while (!generating.IsCompleted)
            {
                Resume();
                await UniTask.Yield();
            }
        }

        // Once per generation, whichever way it ended: its replay disposed, which hands the scene back to the main
        // replay, then its result added or released.
        private void End(RecordQueries queries, TResult result)
        {
            try
            {
                queries.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{GetType().Name}: releasing the generation failed (internal error).\n{e}");
            }

            _running = null;
            if (player != null)
                player.IsAnalysisGenerating = false;

            try
            {
                if (Status == AnalysisStatus.Done)
                {
                    Generated?.Invoke(result);
                    return;
                }

                result?.Release();
                Discarded?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        /// <summary>Its place in the Window menu, lowest first, then by title. The built-in analyses are 0 to 3, to come
        /// first in the order they always had; the others come after them by default.</summary>
        protected virtual int Order => int.MaxValue;

        int IPanelAnalysis.Order => Order;

        AnalysisPanel IPanelAnalysis.CreatePanel(Player.Player player)
        {
            this.player = player;
            return new AnalysisPanel<TParameters, TResult>(this);
        }
    }

    /// <summary>Thrown by an analysis to fail its generation with a message for the user, shown in its panel; any
    /// other exception is an internal error.</summary>
    public sealed class AddonException : Exception
    {
        public AddonException(string message) : base(message)
        {
        }
    }

    /// <summary>What <see cref="AnalysisPanels"/> needs of an <see cref="Analysis{TParameters,TResult}"/>, whatever its
    /// parameters and results.</summary>
    internal interface IPanelAnalysis
    {
        string Title { get; }

        int Order { get; }

        /// <summary>Sets it up to analyse the records <paramref name="player"/> replays, and builds its panel.
        /// </summary>
        AnalysisPanel CreatePanel(Player.Player player);
    }
}
