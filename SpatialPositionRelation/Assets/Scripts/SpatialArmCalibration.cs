using System;
using UnityEngine;

/// <summary>Bind the reference hierarchy in place and locate inspection datums.</summary>
public static class SpatialArmCalibration
{
    public static void BindReferenceAssembly(SpatialCraftAssembly station, SpatialCraftAssembly visitor)
    {
        Transform firstJoint = station.armJoints[0];
        Transform basePart = firstJoint.parent.parent.parent;
        Transform tool = station.armJoints[6].Find("关节7坐标（1）");
        Transform fixture = visitor.referenceVisual.Find("轴/轴顶点/InsertionPoint");
        if (basePart.name != "基座" || tool == null || fixture == null || visitor.dockingPort == null)
            throw new InvalidOperationException("参考装配缺少基座、夹爪坐标或捕获目标");

        MeshFilter baseMesh = basePart.GetComponent<MeshFilter>();
        if (baseMesh == null || baseMesh.sharedMesh == null)
            throw new InvalidOperationException("参考装配缺少基座网格");
        Vector3 back = basePart.TransformPoint(new Vector3(0, 0, baseMesh.sharedMesh.bounds.min.z));
        station.armBasePivot = Anchor(firstJoint.parent, "基座第一轴基准", firstJoint.position);
        station.armBaseFoot = Anchor(basePart, "基座后接合点", back);
        station.armBaseSeat = Anchor(station.transform, "舱体基座安装面测点", HullSurface(station, back));
        station.gripperDatum = tool;
        visitor.grappleDatum = visitor.dockingPort;
        visitor.grappleFoot = fixture;
        visitor.grappleSeat = Anchor(visitor.transform, "舱体捕获座安装面测点", HullSurface(visitor, fixture.position));

        // Only the station operates its arm. The visitor uses the same reference asset.
        visitor.armJoints[0].parent.parent.parent.gameObject.SetActive(false);
        foreach (SpatialOccluderIdentity identity in visitor.GetComponentsInChildren<SpatialOccluderIdentity>(true))
            if (identity.category == "SelfArm") identity.gameObject.SetActive(false);
    }

    private static Transform Anchor(Transform parent, string name, Vector3 world)
    {
        var marker = new GameObject(name).transform;
        marker.SetParent(parent, false);
        marker.position = world;
        return marker;
    }

    private static Vector3 HullSurface(SpatialCraftAssembly craft, Vector3 pivot)
    {
        Transform hull = craft.referenceVisual.Find("航天器本身");
        Collider[] hullColliders = hull.GetComponentsInChildren<Collider>();
        if (hullColliders.Length == 0) throw new InvalidOperationException("舱体缺少可标定表面");
        Bounds bounds = hullColliders[0].bounds;
        foreach (Collider collider in hullColliders) bounds.Encapsulate(collider.bounds);
        Vector3 direction = (bounds.center - pivot).normalized;
        // Start outside the shell even if a replacement hull puts the datum inside its bounds.
        var ray = new Ray(pivot - direction * bounds.size.magnitude, direction);
        float distance = float.PositiveInfinity;
        Vector3 foot = Vector3.zero;
        foreach (Collider collider in hullColliders)
            if (!collider.isTrigger && collider.bounds.IntersectRay(ray) &&
                collider.Raycast(ray, out RaycastHit hit, bounds.size.magnitude * 3) && hit.distance < distance)
            {
                distance = hit.distance;
                foot = hit.point;
            }
        if (float.IsPositiveInfinity(distance)) throw new InvalidOperationException("无法在舱体网格上定位安装面：" + craft.craftId);
        return foot;
    }

}
