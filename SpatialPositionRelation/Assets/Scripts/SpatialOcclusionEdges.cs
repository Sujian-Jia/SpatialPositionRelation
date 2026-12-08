using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Angular clearance of the actual ray-collision geometry, in sensor-centred directions.</summary>
internal sealed class SpatialOcclusionEdges
{
    internal const float TargetRayMarginM = 0.03f;

    private sealed class Tree
    {
        internal struct Node
        {
            public Bounds bounds;
            public int start, count, left, right;
        }

        internal readonly Node[] nodes;
        internal readonly int[] order;

        internal Tree(Bounds[] bounds)
        {
            order = new int[bounds.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var result = new List<Node>();
            if (order.Length != 0) Build(bounds, result, 0, order.Length);
            nodes = result.ToArray();
        }

        private int Build(Bounds[] bounds, List<Node> result, int start, int count)
        {
            Bounds combined = bounds[order[start]];
            Bounds centres = new Bounds(combined.center, Vector3.zero);
            for (int i = start + 1; i < start + count; i++)
            {
                combined.Encapsulate(bounds[order[i]]);
                centres.Encapsulate(bounds[order[i]].center);
            }
            int index = result.Count;
            result.Add(default);
            if (count <= 6) result[index] = new Node { bounds = combined, start = start, count = count };
            else
            {
                Vector3 size = centres.size;
                int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
                int leftCount = count / 2;
                PartitionAtMedian(bounds, axis, start, start + count - 1, start + leftCount);
                int left = Build(bounds, result, start, leftCount);
                int right = Build(bounds, result, start + leftCount, count - leftCount);
                result[index] = new Node { bounds = combined, left = left, right = right };
            }
            return index;
        }
        private void PartitionAtMedian(Bounds[] bounds, int axis, int lo, int hi, int median)
        {
            while (lo < hi)
            {
                float pivot = bounds[order[(lo + hi) / 2]].center[axis];
                int left = lo, right = hi;
                while (left <= right)
                {
                    while (bounds[order[left]].center[axis] < pivot) left++;
                    while (bounds[order[right]].center[axis] > pivot) right--;
                    if (left > right) break;
                    int swap = order[left];
                    order[left++] = order[right];
                    order[right--] = swap;
                }
                if (median <= right) hi = right;
                else if (median >= left) lo = left;
                else return;
            }
        }
    }

    private sealed class Surface
    {
        internal readonly Vector3[] vertices;
        internal readonly int[] triangles;
        internal readonly Tree tree;
        internal Bounds Bounds => tree.nodes[0].bounds;

        internal Surface(Vector3[] vertices, int[] triangles)
        {
            this.vertices = vertices;
            this.triangles = triangles;
            var bounds = new Bounds[triangles.Length / 3];
            for (int i = 0; i < bounds.Length; i++)
            {
                var triangle = new Bounds(vertices[triangles[3 * i]], Vector3.zero);
                triangle.Encapsulate(vertices[triangles[3 * i + 1]]);
                triangle.Encapsulate(vertices[triangles[3 * i + 2]]);
                bounds[i] = triangle;
            }
            tree = new Tree(bounds);
        }
    }

    private sealed class Part
    {
        internal Collider collider;
        internal Transform identityPath;
        internal Matrix4x4 localToGroup;
        internal Mesh mesh;
        internal Bounds localBounds;
        internal bool box;

        internal Surface GetSurface()
        {
            if (box) return boxSurface;
            if (!surfaces.TryGetValue(mesh, out Surface surface))
            {
                int[] triangles = mesh.triangles;
                surface = triangles.Length != 0 ? new Surface(mesh.vertices, triangles) : null;
                surfaces.Add(mesh, surface);
            }
            return surface;
        }
    }

    private sealed class Group
    {
        internal readonly List<Part> parts = new List<Part>();
        internal Tree tree;
    }

    private static readonly Dictionary<Mesh, Surface> surfaces = new Dictionary<Mesh, Surface>();
    // Unit box with the same flat faces as BoxCollider. It is transformed by centre, rotation and size below.
    private static readonly Surface boxSurface = new Surface(new[] {
        new Vector3(-.5f,-.5f,-.5f), new Vector3(.5f,-.5f,-.5f), new Vector3(.5f,.5f,-.5f), new Vector3(-.5f,.5f,-.5f),
        new Vector3(-.5f,-.5f,.5f), new Vector3(.5f,-.5f,.5f), new Vector3(.5f,.5f,.5f), new Vector3(-.5f,.5f,.5f)
    }, new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,4,7, 0,7,3, 1,2,6, 1,6,5, 0,1,5, 0,5,4, 3,7,6, 3,6,2 });

    private readonly Dictionary<Transform, Group> groups = new Dictionary<Transform, Group>();

    // A live and a forecast island use the same grouping boundaries as the existing forecast rays.
    internal static HashSet<Transform> MovingRoots(SpatialCraftAssembly craft)
    {
        var roots = new HashSet<Transform>(craft.solarHinges) { craft.transform };
        foreach (Transform joint in craft.armJoints) roots.Add(joint);
        return roots;
    }

    internal static bool CanRaycast(Collider collider) => collider != null && collider.enabled && collider.gameObject.activeInHierarchy && !collider.isTrigger &&
        ((1 << collider.gameObject.layer) & Physics.DefaultRaycastLayers) != 0;

    internal void AddLiveCraft(SpatialCraftAssembly craft)
    {
        var roots = MovingRoots(craft);
        foreach (Collider collider in craft.GetComponentsInChildren<Collider>(true))
        {
            if (collider.GetComponentInParent<SpatialOccluderIdentity>(true) == null) continue;
            Transform root = collider.transform;
            while (!roots.Contains(root)) root = root.parent;
            Add(root, collider, collider.transform, root.worldToLocalMatrix);
        }
    }

    internal void Add(Transform moving, Collider collider, Transform original, Matrix4x4 worldToGroup)
    {
        Mesh asset = null;
        Bounds bounds;
        Matrix4x4 colliderToWorld = collider.transform.localToWorldMatrix;
        if (collider is BoxCollider box)
        {
            Vector3 scale = box.transform.lossyScale;
            scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            colliderToWorld = Matrix4x4.TRS(box.transform.TransformPoint(box.center), box.transform.rotation,
                Vector3.Scale(box.size, scale));
            bounds = boxSurface.Bounds;
        }
        else if (collider is MeshCollider mesh && !mesh.convex && mesh.sharedMesh != null)
        {
            asset = mesh.sharedMesh;
            if (!asset.isReadable)
                throw new InvalidOperationException("遮挡网格未启用读取：" + asset.name);
            bounds = asset.bounds;
        }
        else throw new InvalidOperationException("不支持此遮挡碰撞体的轮廓：" + collider.name + " / " + collider.GetType().Name);

        if (!groups.TryGetValue(moving, out Group group))
        {
            group = new Group();
            groups.Add(moving, group);
        }
        group.parts.Add(new Part { collider = collider, identityPath = original,
            localToGroup = worldToGroup * colliderToWorld, mesh = asset, localBounds = bounds, box = collider is BoxCollider });
        group.tree = null;
    }

    internal void Seal()
    {
        foreach (Group group in groups.Values)
        {
            if (group.tree != null) continue;
            var bounds = new Bounds[group.parts.Count];
            for (int i = 0; i < bounds.Length; i++)
            {
                Part part = group.parts[i];
                Bounds local = part.localBounds;
                bounds[i] = new Bounds(part.localToGroup.MultiplyPoint3x4(local.center),
                    2 * TransformedExtents(part.localToGroup, local.extents));
            }
            group.tree = new Tree(bounds);
        }
    }

    internal float Measure(Vector3 origin, Vector3 ray, Transform ignore, float upperLimitDeg,
        out SpatialOccluderIdentity nearestPart)
    {
        nearestPart = null;
        float range = ray.magnitude - TargetRayMarginM;
        if (range <= 0) return float.PositiveInfinity;
        var query = new Query {
            direction = ray.normalized,
            range = range,
            rangeSquared = range * range,
            cosine = upperLimitDeg < 90 ? Mathf.Cos(upperLimitDeg * Mathf.Deg2Rad) : 0
        };
        foreach (var entry in groups)
        {
            Matrix4x4 toApex = entry.Key.localToWorldMatrix;
            toApex.m03 -= origin.x;
            toApex.m13 -= origin.y;
            toApex.m23 -= origin.z;
            SearchGroup(entry.Value, 0, toApex, ignore, ref query);
        }
        if (query.nearest != null)
            nearestPart = query.nearest.GetComponentInParent<SpatialOccluderIdentity>();
        return query.found ? Mathf.Atan2(query.sine, query.cosine) * Mathf.Rad2Deg : float.PositiveInfinity;
    }

    private struct Query
    {
        public Vector3 direction;
        public float range, rangeSquared, cosine, sine;
        public bool found;
        public Transform part, nearest;
    }

    private static Vector3 TransformedExtents(Matrix4x4 m, Vector3 e) => new Vector3(
        Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
        Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
        Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);

    // Bounds only prune. All returned angles come from the original triangle surfaces.
    private static bool MayImprove(Bounds bounds, Matrix4x4 toApex, ref Query query)
    {
        Vector3 centre = toApex.MultiplyPoint3x4(bounds.center);
        float radius = TransformedExtents(toApex, bounds.extents).magnitude + 1e-5f;
        float lengthSquared = centre.sqrMagnitude;
        float maxReach = query.range + radius;
        if (lengthSquared > maxReach * maxReach) return false;
        float axial = Vector3.Dot(centre, query.direction);
        if (axial + radius <= 0) return false;
        float radiusSquared = radius * radius;
        if (!query.found && query.cosine == 0 || lengthSquared <= radiusSquared) return true;
        float lateralSquared = Mathf.Max(0, lengthSquared - axial * axial);
        if (axial > 0 && lateralSquared <= radiusSquared) return true;
        float lateral = Mathf.Sqrt(lateralSquared);
        float cosineBound = (axial * Mathf.Sqrt(lengthSquared - radiusSquared) + lateral * radius) / lengthSquared;
        return cosineBound + 1e-6f >= query.cosine;
    }

    private static void SearchGroup(Group group, int index, Matrix4x4 toApex, Transform ignore, ref Query query)
    {
        Tree.Node node = group.tree.nodes[index];
        if (!MayImprove(node.bounds, toApex, ref query)) return;
        if (node.count == 0)
        {
            SearchGroup(group, node.left, toApex, ignore, ref query);
            SearchGroup(group, node.right, toApex, ignore, ref query);
            return;
        }
        for (int i = node.start; i < node.start + node.count; i++)
        {
            Part part = group.parts[group.tree.order[i]];
            if (!CanRaycast(part.collider) || ignore != null &&
                (part.identityPath == ignore || part.identityPath.IsChildOf(ignore))) continue;
            Matrix4x4 partToApex = toApex * part.localToGroup;
            if (!MayImprove(part.localBounds, partToApex, ref query)) continue;
            if (part.box && part.localBounds.Contains(partToApex.inverse.MultiplyPoint3x4(Vector3.zero))) continue;
            Surface surface = part.GetSurface();
            if (surface != null)
            {
                query.part = part.identityPath;
                SearchSurface(surface, 0, partToApex, partToApex.determinant < 0,
                    !part.box && Physics.queriesHitBackfaces, ref query);
            }
        }
    }

    private static void SearchSurface(Surface surface, int index, Matrix4x4 toApex,
        bool mirrored, bool doubleSided, ref Query query)
    {
        Tree.Node node = surface.tree.nodes[index];
        if (!MayImprove(node.bounds, toApex, ref query)) return;
        if (node.count == 0)
        {
            SearchSurface(surface, node.left, toApex, mirrored, doubleSided, ref query);
            SearchSurface(surface, node.right, toApex, mirrored, doubleSided, ref query);
            return;
        }
        for (int i = node.start; i < node.start + node.count; i++)
        {
            int t = 3 * surface.tree.order[i];
            Vector3 a = toApex.MultiplyPoint3x4(surface.vertices[surface.triangles[t]]);
            Vector3 b = toApex.MultiplyPoint3x4(surface.vertices[surface.triangles[t + 1]]);
            Vector3 c = toApex.MultiplyPoint3x4(surface.vertices[surface.triangles[t + 2]]);
            Vector3 cross = Vector3.Cross(b - a, c - a);
            float length = cross.magnitude;
            if (length <= 1e-12f) continue;
            Vector3 normal = cross / length;
            float height = Vector3.Dot(normal, a);
            if (!doubleSided && (mirrored ? -height : height) >= 0) continue;
            TestTriangle(a, b, c, normal, height, ref query);
        }
    }

    private static void TestTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, float height, ref Query query)
    {
        if (Mathf.Abs(height) > query.range) return;
        float divisor = Vector3.Dot(normal, query.direction);
        if (divisor != 0)
        {
            float distance = height / divisor;
            if (distance > 0 && distance <= query.range && Inside(query.direction * distance, a, b, c, normal))
            {
                Consider(query.direction * distance, ref query);
                return;
            }
        }
        TestEdge(a, b, ref query);
        TestEdge(b, c, ref query);
        TestEdge(c, a, ref query);
        if (a.sqrMagnitude <= query.rangeSquared && b.sqrMagnitude <= query.rangeSquared &&
            c.sqrMagnitude <= query.rangeSquared) return;
        // The radial limit can cut across a face. The remaining boundary is a circle arc.
        // Its optimum is along the in-plane projection of the sight line or at an edge intersection.
        Vector3 inPlane = query.direction - divisor * normal;
        float radius = Mathf.Sqrt(Mathf.Max(0, query.rangeSquared - height * height));
        Vector3 rim = height * normal + radius * inPlane.normalized;
        if (Inside(rim, a, b, c, normal)) Consider(rim, ref query);
    }

    private static bool Inside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 normal) =>
        Vector3.Dot(Vector3.Cross(b - a, p - a), normal) >= 0 &&
        Vector3.Dot(Vector3.Cross(c - b, p - b), normal) >= 0 &&
        Vector3.Dot(Vector3.Cross(a - c, p - c), normal) >= 0;

    private static void TestEdge(Vector3 a, Vector3 b, ref Query query)
    {
        Vector3 edge = b - a;
        float edgeSquared = edge.sqrMagnitude;
        if (edgeSquared <= 0) return;
        float nearT = -Vector3.Dot(a, edge) / edgeSquared;
        float lo = 0, hi = 1;
        if (a.sqrMagnitude > query.rangeSquared || b.sqrMagnitude > query.rangeSquared)
        {
            float room = query.rangeSquared - (a + nearT * edge).sqrMagnitude;
            if (room < 0) return;
            float halfSpan = Mathf.Sqrt(room / edgeSquared);
            lo = Mathf.Max(0, nearT - halfSpan);
            hi = Mathf.Min(1, nearT + halfSpan);
            if (lo > hi) return;
        }
        Consider(a + lo * edge, ref query);
        Consider(a + hi * edge, ref query);
        Vector3 foot = a + nearT * edge;
        float axial = Vector3.Dot(query.direction, foot);
        if (axial <= 0) return;
        float bestT = nearT + Vector3.Dot(query.direction, edge) * foot.sqrMagnitude / (edgeSquared * axial);
        if (bestT > lo && bestT < hi) Consider(a + bestT * edge, ref query);
    }

    private static void Consider(Vector3 point, ref Query query)
    {
        float axial = Vector3.Dot(point, query.direction);
        if (axial <= 0) return;
        float cosine = axial / point.magnitude;
        if (cosine + 1e-7f < query.cosine) return;
        float sine = Vector3.Cross(point, query.direction).magnitude / point.magnitude;
        if (query.found && sine >= query.sine) return;
        query.cosine = cosine;
        query.sine = sine;
        query.found = true;
        query.nearest = query.part;
    }
}

