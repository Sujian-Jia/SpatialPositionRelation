using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The overview draws a mesh-only copy. Native poses, colliders and sensor cameras
// always stay on the original assembly.
internal sealed class SpatialOverviewPreview : IDisposable
{
    private sealed class Node
    {
        public Transform Source, Copy;
        public int JointIndex;
        public MeshRenderer Original, Overlay;
        public bool WasHidden, Replaced;
    }

    private readonly GameObject root;
    private readonly Camera camera;
    private readonly int layer;
    private readonly List<Node> nodes = new List<Node>();
    private readonly float[] nativeJointDegrees;
    private readonly Vector3 jointAxis;
    private bool drawing;
    public bool WholeCraft { get; }
    public Quaternion? Attitude { get; set; }
    public float[] JointDegrees { get; set; }

    public SpatialOverviewPreview(SpatialCraftAssembly craft, Camera camera, bool wholeCraft,
        float[] nativeJointDegrees = null, Vector3 jointAxis = default)
    {
        this.camera = camera;
        this.nativeJointDegrees = nativeJointDegrees;
        this.jointAxis = jointAxis;
        WholeCraft = wholeCraft;
        layer = LayerMask.NameToLayer("SpatialOverviewOverlay");
        if (layer < 0) throw new InvalidOperationException("总览显示层不可用");
        root = new GameObject("Overview preview · " + craft.craftId);
        try
        {
            var source = wholeCraft ? craft.transform : craft.armJoints[0];
            var joints = nativeJointDegrees == null ? Array.Empty<Transform>() : craft.armJoints;
            CopyMeshTree(source, root.transform, joints);
            Camera.onPreCull += BeginOverview;
            Camera.onPostRender += EndOverview;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static bool ValidAngles(float[] values, int count)
    {
        if (values == null || values.Length != count) return false;
        foreach (float value in values)
            if (float.IsNaN(value) || float.IsInfinity(value)) return false;
        return true;
    }

    public static float[] EulerDegrees(Quaternion rotation)
    {
        Vector3 angles = rotation.eulerAngles;
        return new[] { Mathf.DeltaAngle(0, angles.x), Mathf.DeltaAngle(0, angles.y), Mathf.DeltaAngle(0, angles.z) };
    }

    public static Quaternion EulerRotation(float[] angles) => Quaternion.Euler(angles[0], angles[1], angles[2]);

    private void CopyMeshTree(Transform source, Transform parent, Transform[] joints)
    {
        if (source.TryGetComponent<SpatialSensorView>(out _)) return;
        var copy = new GameObject(source.name) { layer = layer };
        copy.transform.SetParent(parent, false);
        var node = new Node { Source = source, Copy = copy.transform, JointIndex = Array.IndexOf(joints, source) };
        nodes.Add(node);
        if (source.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null &&
            source.TryGetComponent(out MeshRenderer renderer))
        {
            copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            node.Original = renderer;
            node.Overlay = copy.AddComponent<MeshRenderer>();
            node.Overlay.sharedMaterials = renderer.sharedMaterials;
            node.Overlay.shadowCastingMode = ShadowCastingMode.Off;
            node.Overlay.forceRenderingOff = true;
        }
        foreach (Transform child in source) CopyMeshTree(child, copy.transform, joints);
    }

    private void BeginOverview(Camera renderingCamera)
    {
        if (renderingCamera != camera || drawing) return;
        drawing = true;
        for (int i = 0; i < nodes.Count; i++)
        {
            Node node = nodes[i];
            if (node.Source == null) continue;
            bool isRoot = i == 0;
            Quaternion rotation = isRoot ? Attitude ?? node.Source.rotation : node.Source.localRotation;
            if (JointDegrees != null && node.JointIndex >= 0)
            {
                int joint = node.JointIndex;
                float delta = Mathf.DeltaAngle(nativeJointDegrees[joint], JointDegrees[joint]);
                rotation *= Quaternion.AngleAxis(delta, jointAxis);
            }
            node.Copy.SetLocalPositionAndRotation(isRoot ? node.Source.position : node.Source.localPosition, rotation);
            node.Copy.localScale = isRoot ? node.Source.lossyScale : node.Source.localScale;
            if (node.Original == null || !node.Original.enabled || !node.Source.gameObject.activeInHierarchy) continue;
            node.WasHidden = node.Original.forceRenderingOff;
            if (node.WasHidden) continue;
            node.Replaced = true;
            node.Original.forceRenderingOff = true;
            node.Overlay.forceRenderingOff = false;
        }
    }

    private void EndOverview(Camera renderingCamera)
    {
        if (renderingCamera != camera || !drawing) return;
        drawing = false;
        foreach (Node node in nodes)
        {
            if (!node.Replaced) continue;
            node.Replaced = false;
            if (node.Original != null) node.Original.forceRenderingOff = node.WasHidden;
            node.Overlay.forceRenderingOff = true;
        }
    }

    public void Dispose()
    {
        EndOverview(camera);
        Camera.onPreCull -= BeginOverview;
        Camera.onPostRender -= EndOverview;
        root.SetActive(false);
        UnityEngine.Object.Destroy(root);
    }
}
