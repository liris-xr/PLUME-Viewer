using System;
using System.Collections.Generic;
using NUnit.Framework;
using PLUME.Sample.Unity;

namespace PLUME.Tests
{
    public class RecordIdsTests
    {
        private const string GameObjectGuid = "00000000-0000-0000-0000-000000000001";
        private const string TransformGuid = "00000000-0000-0000-0000-000000000002";
        private const string ComponentGuid = "00000000-0000-0000-0000-000000000003";
        private const string AssetGuid = "00000000-0000-0000-0000-000000000004";

        private static RecordIds CreateIds()
        {
            var ids = new RecordIds();

            // Declarations are repeated at the start of every keyframe segment.
            for (var segment = 0; segment < 2; segment++)
            {
                ids.Declare(new GameObjectDeclaration { Id = 1, Guid = GameObjectGuid, TransformGuid = TransformGuid });
                ids.Declare(new ComponentDeclaration
                    { Id = 1, Guid = ComponentGuid, GameObject = new GameObjectIdentifier { Id = 1 } });
                ids.Declare(new AssetDeclaration { Id = 1, Guid = AssetGuid, AssetBundlePath = "Custom:T:p:n" });
            }

            return ids;
        }

        [Test]
        public void ResolvesDeclaredIds()
        {
            var ids = CreateIds();
            var component = new ComponentIdentifier { Id = 1 };

            Assert.AreEqual(Guid.Parse(GameObjectGuid), ids.GetGuid(new GameObjectIdentifier { Id = 1 }));
            Assert.AreEqual(Guid.Parse(TransformGuid), ids.GetTransformGuid(new GameObjectIdentifier { Id = 1 }));
            Assert.AreEqual(Guid.Parse(ComponentGuid), ids.GetGuid(component));
            Assert.AreEqual(Guid.Parse(GameObjectGuid), ids.GetGuid(ids.GetGameObject(component)));
            Assert.AreEqual(Guid.Parse(AssetGuid), ids.GetGuid(new AssetIdentifier { Id = 1 }));
            Assert.AreEqual("Custom:T:p:n", ids.GetAssetBundlePath(new AssetIdentifier { Id = 1 }));
        }

        [Test]
        public void IdZeroOrUnsetIsNoObject()
        {
            var ids = CreateIds();

            Assert.AreEqual(Guid.Empty, ids.GetGuid(new GameObjectIdentifier()));
            Assert.AreEqual(Guid.Empty, ids.GetGuid((ComponentIdentifier)null));
            Assert.IsNull(ids.GetGameObject(new ComponentIdentifier()));
            Assert.IsNull(ids.GetAssetBundlePath(null));
        }

        [Test]
        public void UndeclaredIdThrows()
        {
            Assert.Throws<KeyNotFoundException>(() => CreateIds().GetGuid(new GameObjectIdentifier { Id = 2 }));
        }
    }
}
