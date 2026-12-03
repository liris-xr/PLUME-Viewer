using System.Collections;
using System.Collections.Generic;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using PLUME.Sample.Unity;

namespace PLUME
{
    /// <summary>The assets that samples refer to.</summary>
    public static class AssetReferences
    {
        /// <summary>The asset the sample is about, its first field (e.g. MeshUpdate.Mesh): null if not an asset.</summary>
        public static AssetIdentifier Subject(IMessage message)
        {
            var fields = message.Descriptor.Fields.InFieldNumberOrder();
            return fields.Count == 0 ? null : fields[0].Accessor.GetValue(message) as AssetIdentifier;
        }

        /// <summary>The asset identifiers of a message, also in its nested messages.</summary>
        public static IEnumerable<AssetIdentifier> In(IMessage message)
        {
            if (message is AssetIdentifier asset)
            {
                yield return asset;
                yield break;
            }

            foreach (var field in message.Descriptor.Fields.InFieldNumberOrder())
            {
                if (field.FieldType != FieldType.Message || field.IsMap)
                    continue;

                var value = field.Accessor.GetValue(message);
                var items = field.IsRepeated ? (IEnumerable)value : new[] { value };

                foreach (var item in items)
                {
                    if (item is not IMessage nested)
                        continue;

                    foreach (var nestedAsset in In(nested))
                        yield return nestedAsset;
                }
            }
        }
    }
}
