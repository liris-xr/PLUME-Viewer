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

            // Older records repeat declarations at the start of every keyframe segment.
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

        // The bundle address of a sub-asset: its file's GUID, in Unity's format, and its local file id.
        [Test]
        public void AssetAddressIsItsFileGuidAndLocalFileId()
        {
            var ids = CreateIds();
            ids.Declare(new AssetDeclaration
                { Id = 2, Guid = "C2093D1E5E3753D469A09F7A59D056DA", AssetBundlePath = "Custom:T:p:n", LocalFileId = -42 });

            Assert.AreEqual("c2093d1e5e3753d469a09f7a59d056da/-42", ids.GetAssetAddress(new AssetIdentifier { Id = 2 }));
            Assert.IsNull(ids.GetAssetAddress(new AssetIdentifier { Id = 1 }), "Unknown in older records.");
        }

        [Test]
        public void UndeclaredIdThrows()
        {
            Assert.Throws<KeyNotFoundException>(() => CreateIds().GetGuid(new GameObjectIdentifier { Id = 2 }));
        }
    }
}
