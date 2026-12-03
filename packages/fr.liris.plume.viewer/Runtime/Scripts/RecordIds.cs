using System;
using System.Collections.Generic;
using PLUME.Sample.Unity;

namespace PLUME
{
    /// <summary>
    /// The objects a record's samples refer to by id, with their GUIDs. An id is numbered per kind of object from 1:
    /// 0, or an unset identifier, is no object.
    /// </summary>
    public class RecordIds
    {
        private readonly Dictionary<uint, (Guid Guid, Guid TransformGuid)> _gameObjects = new();
        private readonly Dictionary<uint, (Guid Guid, GameObjectIdentifier GameObject)> _components = new();
        private readonly Dictionary<uint, (Guid Guid, string AssetBundlePath, long LocalFileId)> _assets = new();

        // Records before declarations were written once repeat them, identical, at the start of every keyframe segment.
        internal void Declare(GameObjectDeclaration declaration)
        {
            if (!_gameObjects.ContainsKey(declaration.Id))
                _gameObjects[declaration.Id] = (Guid.Parse(declaration.Guid), Guid.Parse(declaration.TransformGuid));
        }

        internal void Declare(ComponentDeclaration declaration)
        {
            if (!_components.ContainsKey(declaration.Id))
                _components[declaration.Id] = (Guid.Parse(declaration.Guid), declaration.GameObject);
        }

        internal void Declare(AssetDeclaration declaration)
        {
            if (!_assets.ContainsKey(declaration.Id))
                _assets[declaration.Id] =
                    (Guid.Parse(declaration.Guid), declaration.AssetBundlePath, declaration.LocalFileId);
        }

        public Guid GetGuid(GameObjectIdentifier id) => Resolve(_gameObjects, id?.Id ?? 0, "game object").Guid;

        public Guid GetTransformGuid(GameObjectIdentifier id) =>
            Resolve(_gameObjects, id?.Id ?? 0, "game object").TransformGuid;

        public Guid GetGuid(ComponentIdentifier id) => Resolve(_components, id?.Id ?? 0, "component").Guid;

        /// <summary>The GameObject of the component, null for no component.</summary>
        public GameObjectIdentifier GetGameObject(ComponentIdentifier id) =>
            Resolve(_components, id?.Id ?? 0, "component").GameObject;

        public Guid GetGuid(AssetIdentifier id) => Resolve(_assets, id?.Id ?? 0, "asset").Guid;

        /// <summary>The asset's path in the record's asset bundle, null for no asset.</summary>
        public string GetAssetBundlePath(AssetIdentifier id) => Resolve(_assets, id?.Id ?? 0, "asset").AssetBundlePath;

        /// <summary>
        /// The asset's address in the bundle, "&lt;file GUID&gt;/&lt;local file id&gt;", which tells it apart from
        /// the other sub-assets of its file: null if unknown (older records) or for no asset.
        /// </summary>
        public string GetAssetAddress(AssetIdentifier id)
        {
            var (guid, _, localFileId) = Resolve(_assets, id?.Id ?? 0, "asset");
            return localFileId == 0 ? null : $"{guid:N}/{localFileId}";
        }

        private static T Resolve<T>(Dictionary<uint, T> declarations, uint id, string kind)
        {
            if (id == 0)
                return default;

            // Declarations come before the first sample using them: a missing one is a corrupt record.
            if (!declarations.TryGetValue(id, out var declaration))
                throw new KeyNotFoundException($"The record uses the {kind} id {id} without declaring it.");

            return declaration;
        }
    }
}
