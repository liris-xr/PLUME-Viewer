#if VFX_ENABLED
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.VFX;

namespace PLUME.Tests
{
    public class VisualEffectPlayerModuleTests
    {
        [Test]
        public void PropertiesOfAnEffectWithoutAsset_AreSkippedAndReportedOnce()
        {
            var go = new GameObject("Effect");
            try
            {
                var module = go.AddComponent<VisualEffectPlayerModule>();
                var effect = go.AddComponent<VisualEffect>();

                // Set anyway, each would log "Value of name ... was not found".
                LogAssert.Expect(LogType.Warning, new Regex("'Effect' has no asset"));
                module.ApplyProperty(null, effect, new VisualEffectProperty { Name = "Spawn Rate", FloatValue = 2 });
                module.ApplyProperty(null, effect, new VisualEffectProperty { Name = "Count", FloatValue = 3 });
                module.OnFramePlayed(null);
                module.ApplyProperty(null, effect, new VisualEffectProperty { Name = "Count", FloatValue = 4 });
                module.OnFramePlayed(null);
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
#endif
