using System;
using System.Collections.Concurrent;
using System.Reflection;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using UnityEngine;
using Type = System.Type;

namespace PLUME
{
    public interface ISample
    {
        ulong Timestamp { get; }
        bool HasTimestamp { get; }
    }

    public interface ISample<out TP> : ISample
    {
        TP Payload { get; }
    }

    public static class RawSampleUtils
    {
        // Unpacked by the loading threads.
        private static readonly ConcurrentDictionary<string, bool> ReportedUnknownTypes = new();

        // Creates the RawSample of a payload type: built once per type, as reflection for each of the millions of
        // samples of a record took most of its loading time.
        private static readonly ConcurrentDictionary<Type, Func<ulong?, IMessage, RawSample>> Factories = new();

        private static readonly MethodInfo CreateMethod =
            typeof(RawSampleUtils).GetMethod(nameof(Create), BindingFlags.NonPublic | BindingFlags.Static);

        public static RawSample UnpackAsRawSample(ulong? timestamp, Any payload, TypeRegistry sampleTypeRegistry)
        {
            var unpackedPayload = payload.Unpack(sampleTypeRegistry);

            if (unpackedPayload == null)
            {
                if (ReportedUnknownTypes.TryAdd(payload.TypeUrl, true))
                    Debug.LogWarning($"Samples of type '{payload.TypeUrl}' are ignored, the first one at timestamp " +
                                     $"{(timestamp.HasValue ? timestamp.Value.ToString() : "none")}: the type is " +
                                     "not in the sample type registry, so these recorded changes are not replayed.");
                return null;
            }

            var create = Factories.GetOrAdd(unpackedPayload.GetType(), type =>
                (Func<ulong?, IMessage, RawSample>)CreateMethod.MakeGenericMethod(type)
                    .CreateDelegate(typeof(Func<ulong?, IMessage, RawSample>)));
            return create(timestamp, unpackedPayload);
        }

        private static RawSample Create<TP>(ulong? timestamp, IMessage payload) where TP : IMessage
        {
            return new RawSample<TP>(timestamp, (TP)payload);
        }
    }

    public abstract class RawSample : ISample<IMessage>
    {
        public ulong Timestamp { get; }
        public bool HasTimestamp { get; }

        public IMessage Payload { get; }

        protected RawSample(ulong? timestamp, IMessage payload)
        {
            Timestamp = timestamp ?? default;
            HasTimestamp = timestamp.HasValue;
            Payload = payload;
        }
    }

    public class RawSample<TP> : RawSample, ISample<TP> where TP : IMessage
    {
        public new TP Payload => (TP)base.Payload;

        public RawSample(ulong? timestamp, TP payload) : base(timestamp, payload)
        {
        }
    }
}