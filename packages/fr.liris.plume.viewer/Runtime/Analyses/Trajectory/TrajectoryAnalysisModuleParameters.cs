using System;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Viewer.Analysis.Trajectory
{
    [ParametersLayout("trajectory_options")]
    public class TrajectoryAnalysisModuleParameters : AnalysisParameters
    {
        // The object the viewer's scenes suggested by default, that of the record they were set up for: other
        // records do not have it, the hint falling back to the main camera.
        private const string DefaultObjectId = "33b60d91957b471caf8b05fbcfd37d5d";

        [Header("Source")]
        [Hint(DefaultObjectId, Tag = "MainCamera")]
        [RequiredComponents("Transform", Reference = ObjectReference.Component)]
        public Guid Object;

        [Header("Settings")]
        public bool IncludeRotations;

        [AllowEmpty]
        public string[] Markers = { };

        [Unit("m")]
        [Tooltip("A move longer than this between two frames is a teleport.")]
        public float TeleportTolerance = 0.1f;

        [Tooltip("Splits the trajectory at teleports rather than drawing them.")]
        public bool TeleportSegments = true;

        [Unit("m")]
        [Tooltip("Decimation tolerance: points closer than this to the simplified line are dropped.")]
        public float Decimation = 0.01f;
    }
}
