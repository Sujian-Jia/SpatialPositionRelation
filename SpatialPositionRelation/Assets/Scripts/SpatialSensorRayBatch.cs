using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

/// <summary>Runs the realtime sensors' rays against one synchronized default physics scene.</summary>
internal sealed class SpatialSensorRayBatch
{
    private const int MaxHits = 16;
    private const int RaysPerJob = 16;
    private const float NearTieM = 0.0001f;
    private readonly List<Query> queries = new List<Query>(1024);
    internal int Count => queries.Count;
    internal int FallbackCount { get; private set; }

    internal enum Kind { Marker, Area, Sun }

    private struct Query
    {
        internal Vector3 origin, direction;
        internal float distance, weight;
        internal Transform ignore;
        internal Kind kind;
        internal SpatialSensorViewBase.Calculation output;
    }

    internal void Add(Vector3 origin, Vector3 direction, float distance, Transform ignore,
                      Kind kind, float weight, SpatialSensorViewBase.Calculation output)
    {
        queries.Add(new Query { origin = origin, direction = direction, distance = distance,
            ignore = ignore, kind = kind, weight = weight, output = output });
    }

    internal void Execute()
    {
        FallbackCount = 0;
        if (queries.Count == 0) return;
        using var commandBuffer = new NativeArray<RaycastCommand>(queries.Count, Allocator.TempJob);
        var commands = commandBuffer;
        using var hits = new NativeArray<RaycastHit>(queries.Count * MaxHits, Allocator.TempJob);
        var parameters = new QueryParameters(Physics.DefaultRaycastLayers, false,
                                             QueryTriggerInteraction.Ignore, Physics.queriesHitBackfaces);
        for (int i = 0; i < queries.Count; ++i)
        {
            Query q = queries[i];
            // RaycastAll normalizes its input and then constructs a Ray, which normalizes again.
            // Match that direction for grazing intersections. RaycastCommand stores its input as-is.
            var ray = new Ray(q.origin, q.direction / q.direction.magnitude);
            commands[i] = new RaycastCommand(Physics.defaultPhysicsScene, ray.origin, ray.direction, parameters, q.distance);
        }
        RaycastCommand.ScheduleBatch(commands, hits, RaysPerJob, MaxHits, default).Complete();
        for (int i = 0; i < queries.Count; ++i)
        {
            Query q = queries[i];
            int start = i * MaxHits;
            Collider selected = null;
            SpatialOccluderIdentity identity = null;
            float closest = float.PositiveInfinity;
            float runnerUp = float.PositiveInfinity;
            int count = 0;
            for (; count < MaxHits; ++count)
            {
                RaycastHit hit = hits[start + count];
                Collider collider = hit.collider;
                if (collider == null) break;
                if (!Accept(hit, collider, q.kind, q.ignore, out SpatialOccluderIdentity candidate)) continue;
                if (hit.distance < closest)
                {
                    runnerUp = closest;
                    selected = collider;
                    identity = candidate;
                    closest = hit.distance;
                }
                else if (hit.distance < runnerUp) runnerUp = hit.distance;
            }
            // A full buffer can omit an eligible hit. Resolve near ties with the full set.
            if (count == MaxHits || runnerUp - closest <= NearTieM)
            {
                ++FallbackCount;
                selected = CastSerial(q.origin, q.direction, q.distance, q.kind, q.ignore, out identity, out closest);
            }
            else if (q.kind == Kind.Marker && selected != null)
            {
                // Job and main-thread scene queries can report different low bits on the same mesh.
                // Measure the selected collider using the same query in both paths.
                if (selected.Raycast(new Ray(q.origin, q.direction), out RaycastHit measured, q.distance))
                    closest = measured.distance;
                else
                {
                    ++FallbackCount;
                    selected = CastSerial(q.origin, q.direction, q.distance, q.kind, q.ignore, out identity, out closest);
                }
            }
            q.output.Accept(q.kind, q.weight, selected, identity, closest);
        }
    }

    internal static Collider CastSerial(Vector3 origin, Vector3 direction, float distance, Kind kind,
                                        Transform ignore, out SpatialOccluderIdentity identity, out float closest)
    {
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, distance,
                                  Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        Collider nearest = null;
        Collider selected = null;
        identity = null;
        closest = float.PositiveInfinity;
        string selectedKey = null;
        foreach (RaycastHit hit in hits)
        {
            if (selected != null && hit.distance - closest > NearTieM) break;
            Collider collider = hit.collider;
            if (collider == null || !Accept(hit, collider, kind, ignore, out SpatialOccluderIdentity candidate)) continue;
            if (selected == null)
            {
                closest = hit.distance;
                nearest = collider;
                selected = collider;
                identity = candidate;
                continue;
            }
            // Coincident CAD meshes can exchange order when the physics tree is synchronised.
            // Prefer a stable CAD identity within the intersection tolerance only.
            selectedKey ??= IdentityKey(selected, identity);
            string candidateKey = IdentityKey(collider, candidate);
            if (StringComparer.Ordinal.Compare(candidateKey, selectedKey) >= 0) continue;
            selected = collider;
            identity = candidate;
            selectedKey = candidateKey;
        }
        if (kind == Kind.Marker && nearest != null &&
            nearest.Raycast(new Ray(origin, direction), out RaycastHit measured, distance))
            closest = measured.distance;
        return selected;
    }

    private static string IdentityKey(Collider collider, SpatialOccluderIdentity identity)
    {
        if (identity == null) identity = collider.GetComponentInParent<SpatialOccluderIdentity>();
        return identity != null ? identity.partId : "UNIDENTIFIED:" + collider.gameObject.name;
    }

    private static bool Accept(RaycastHit hit, Collider collider, Kind kind, Transform ignore,
                               out SpatialOccluderIdentity identity)
    {
        identity = null;
        if (kind == Kind.Sun) return hit.distance > 0.05f;
        if (ignore != null && (collider.transform == ignore || collider.transform.IsChildOf(ignore))) return false;
        identity = collider.GetComponentInParent<SpatialOccluderIdentity>();
        return identity != null;
    }
}
