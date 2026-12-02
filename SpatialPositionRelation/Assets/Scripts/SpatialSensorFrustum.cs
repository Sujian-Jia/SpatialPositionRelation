using UnityEngine;

public abstract partial class SpatialSensorViewBase
{
    public bool ShowRays { get; set; }
    public float SensorVerticalFov => configuration == null ? 32 : Mathf.Clamp(configuration.verticalFovDeg, 1, 179);
    public float OpticalAspect
    {
        get
        {
            if (configuration == null) return 1;
            Vector2 tangent = ViewTangents();
            return tangent.x / tangent.y;
        }
    }

    private Vector2 ViewTangents() => new Vector2(
        Mathf.Tan(Mathf.Clamp(configuration.horizontalFovDeg, 1, 179) * Mathf.Deg2Rad * 0.5f),
        Mathf.Tan(SensorVerticalFov * Mathf.Deg2Rad * 0.5f));

    private const int ConeSegments = 64;
    private static readonly int[] ConeFaces = CreateConeFaces();
    private readonly Vector3[] coneVertices = new Vector3[ConeSegments + 1];
    private Mesh frustumMesh;
    private Vector3 previousFrustumSize;

    private void LateUpdate() => DrawFrustum();

    private void OnDestroy()
    {
        if (frustumMesh != null) Destroy(frustumMesh);
    }

    public void DrawFrustum()
    {
        if (frustumFilter == null || frustumSurface == null) return;
        frustumSurface.enabled = ShowRays && configuration != null;
        if (!frustumSurface.enabled) return;
        float length = Mathf.Clamp(float.IsInfinity(frustumDistance) ? 18 : frustumDistance, 4, 50);
        Vector2 radius = length * ViewTangents();
        Vector3 size = new Vector3(radius.x, radius.y, length);
        bool create = frustumMesh == null;
        if (create)
        {
            frustumMesh = new Mesh { name = "Open sensor cone" };
            frustumFilter.sharedMesh = frustumMesh;
        }
        if (create || size != previousFrustumSize)
        {
            // The surface is under the optical camera, but the legacy lengths are world metres.
            Transform meshSpace = frustumFilter.transform;
            // Retain the horizontal/vertical edge angles and axial range of the original overlay.
            // Equal angles make a circle. Different angles make an ellipse with those same half-axes.
            for (int i = 0; i < ConeSegments; i++)
            {
                float angle = i * (2f * Mathf.PI / ConeSegments);
                coneVertices[i + 1] = ToMeshSpace(meshSpace,
                    new Vector3(radius.x * Mathf.Cos(angle), radius.y * Mathf.Sin(angle), length));
            }
            frustumMesh.vertices = coneVertices;
            if (create) frustumMesh.triangles = ConeFaces;
            frustumMesh.RecalculateBounds();
            previousFrustumSize = size;
        }
    }

    internal void CaptureFrustumTelemetry(SpatialSensorTelemetry result)
    {
        // Update the rendered cone for this cycle before sampling its mesh vertex.
        DrawFrustum();
        if (frustumMesh == null || !frustumSurface.enabled || sensorCamera == null) return;
        result.frustumVertex = frustumFilter.transform.TransformPoint(coneVertices[0]);
        result.frustumOriginErrorM = Vector3.Distance(result.frustumVertex, result.opticalCenter);
        result.frustumVisible = true;
    }

    private static int[] CreateConeFaces()
    {
        var triangles = new int[3 * ConeSegments];
        for (int i = 0; i < ConeSegments; i++)
        {
            triangles[3 * i + 1] = i + 1;
            triangles[3 * i + 2] = (i + 1) % ConeSegments + 1;
        }
        return triangles;
    }

    private static Vector3 ToMeshSpace(Transform meshSpace, Vector3 opticalMetres) =>
        meshSpace.InverseTransformVector(meshSpace.rotation * opticalMetres);
}
