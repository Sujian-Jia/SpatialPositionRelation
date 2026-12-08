using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 按传感器位姿、视场和物理射线估算目标可见程度与受光程度。
/// partial 表示同一个类拆在多个源文件；MonoBehaviour 可由 Unity 放进场景并随生命周期运行。
/// </summary>
public abstract partial class SpatialSensorViewBase : MonoBehaviour
{
    /// <summary>
    /// 描述目标表面投影近似算法的离散采样参数。
    /// 每个面朝传感器的盒面切成 4×4 个小格；最多挑 8 个 Renderer；太阳圆面另在中心外取 8 点；日面的角半径常数单位为度。
    /// 这些是计算近似用的固定取值，不是场景距离。
    /// </summary>
    private const int ProjectedAreaGridResolution = 4;
    private const int ProjectedAreaMaxRenderers = 8;
    private const int SunDiskRingSamples = 8;
    private const float SunAngularRadiusDeg = 0.2666f;

    public string sensorId;
    public Camera sensorCamera;
    public MeshFilter frustumFilter;
    public MeshRenderer frustumSurface;
    [NonSerialized] public SpatialSensorConfig configuration;
    [NonSerialized] public SpatialSensorTelemetry latest = new SpatialSensorTelemetry();

    private Transform installationPoint;
    private float frustumDistance = 18;
    internal delegate float ForecastRaycast(Vector3 origin, Vector3 endpoint, Transform ignore, bool sun, out SpatialOccluderIdentity hitPart);
    internal ForecastRaycast ForecastRay { private get; set; }
    internal SpatialOcclusionEdges OcclusionEdges { private get; set; }

    /// <summary>
    /// 把配置文件里的传感器安装位置、角度和视场套用到当前场景对象。
    /// Transform 是场景物体的位置、旋转和父子层级；localPosition 和 localRotation 都相对父物体。
    /// 位置输入按米解释。模型安装点存在时通过父空间变换取得偏移，抵消模型层级的缩放，保留米制偏移。
    /// 相机视场和宽高比取自与入场判定、视场绘制相同的配置半角。
    /// </summary>
    public void ApplyConfiguration(SpatialSensorConfig config, Transform mount, Transform installation = null)
    {
        if (config == null) return;
        configuration = config;
        sensorId = config.id;
        Transform parent = mount != null ? mount : transform.parent;
        if (parent != null && transform.parent != parent) transform.SetParent(parent, false);
        float[] position = config.localPositionM ?? Array.Empty<float>();
        float[] euler = config.localEulerDeg ?? Array.Empty<float>();
        installationPoint = installation;
        Vector3 offsetM = new Vector3(Value(position, 0), Value(position, 1), Value(position, 2));
        // 安装点随机构继承姿态。偏移在父坐标轴中用米表达，避免被 FBX 的比例再次缩小。
        transform.localPosition = installation != null
            ? parent.InverseTransformVector(parent.rotation * offsetM) : offsetM;
        transform.localRotation = Quaternion.Euler(Value(euler, 0), Value(euler, 1), Value(euler, 2));
        if (sensorCamera != null)
        {
            sensorCamera.enabled = config.enabled;
            sensorCamera.fieldOfView = SensorVerticalFov;
            sensorCamera.aspect = OpticalAspect;
        }
    }

    /// <summary>
    /// 汇总一个传感器当前的目标可见、遮挡和太阳照射数据。
    /// 输入点逐个按视场锥和射线判遮挡；后续投影面积和太阳可见度用各自的采样近似。
    /// 可见率=visible/inFov（无入场点时设 0）；Qt 表格另以 visible/total 显示点数比。归一化光照=地影时 0，否则 max(0, 入口法线·向日单位向量)×日面可见率。配置关闭或缺目标/采样时保留 OutOfFov 初始状态。
    /// </summary>
    public SpatialSensorTelemetry Calculate(Transform target, Vector3[] samplePoints, Vector3 sunDirection,
                                            bool earthShadow, Quaternion bodyRotation, long sequence,
                                            Transform[] adjustmentJoints = null,
                                            Renderer[] targetRenderers = null, string targetId = "ACTIVE_TARGET",
                                            string targetCraftId = "", bool targetResolved = true,
                                            Transform targetFeatureToIgnore = null, string pointKind = "marker")
    {
        return PrepareCalculation(null, target, samplePoints, sunDirection, earthShadow, bodyRotation,
            adjustmentJoints, targetRenderers, targetId, targetCraftId, targetResolved, targetFeatureToIgnore, pointKind).Finish();
    }

    internal sealed class Calculation
    {
        internal readonly SpatialSensorViewBase view;
        internal readonly SpatialSensorTelemetry result;
        internal readonly Dictionary<string, SpatialBlockerData> blockers = new Dictionary<string, SpatialBlockerData>();
        internal readonly List<string> sunBlockers = new List<string>();
        internal Vector3 sunDirection;
        internal bool earthShadow, valid;
        internal float totalArea, areaInFov, visibleArea, minimumDistance;
        internal float nearestBlockerM = float.PositiveInfinity;
        internal SpatialOccluderIdentity nearestBlocker;
        internal Vector3[] markerPoints;
        internal Transform markerIgnore;

        internal Calculation(SpatialSensorViewBase view, SpatialSensorTelemetry result)
        {
            this.view = view;
            this.result = result;
        }

        internal void Accept(SpatialSensorRayBatch.Kind kind, float weight, Collider collider,
                             SpatialOccluderIdentity identity, float distance)
        {
            if (kind == SpatialSensorRayBatch.Kind.Sun)
            {
                if (collider == null) result.sunVisibleSampleCount++;
                else
                {
                    var id = collider.GetComponentInParent<SpatialOccluderIdentity>();
                    string key = id != null && !string.IsNullOrEmpty(id.partId)
                        ? id.partId : "UNIDENTIFIED:" + collider.gameObject.name;
                    if (!sunBlockers.Contains(key)) sunBlockers.Add(key);
                }
            }
            else if (identity != null)
            {
                AddBlocker(blockers, identity);
                if (kind == SpatialSensorRayBatch.Kind.Marker)
                    RetainNearest(distance, identity, ref nearestBlockerM, ref nearestBlocker);
            }
            else if (kind == SpatialSensorRayBatch.Kind.Marker) result.visibleCount++;
            else
            {
                visibleArea += weight;
                result.visibleTargetAreaSampleCount++;
            }
        }

        internal SpatialSensorTelemetry Finish() => valid ? view.FinishCalculation(this) : result;
    }

    internal Calculation PrepareCalculation(SpatialSensorRayBatch batch, Transform target, Vector3[] samplePoints,
        Vector3 sunDirection, bool earthShadow, Quaternion bodyRotation, Transform[] adjustmentJoints,
        Renderer[] targetRenderers, string targetId, string targetCraftId, bool targetResolved,
        Transform targetFeatureToIgnore, string pointKind)
    {
        var result = new SpatialSensorTelemetry {
            id = sensorId, targetId = targetId, targetCraftId = targetCraftId,
            targetResolved = targetResolved, status = "OutOfFov", recommendation = "目标在视场外"
        };
        var plan = new Calculation(this, result) { sunDirection = sunDirection, earthShadow = earthShadow };
        if (configuration == null || !configuration.enabled || target == null || samplePoints == null)
            return plan;
        plan.valid = true;
        plan.markerPoints = samplePoints;
        plan.markerIgnore = targetFeatureToIgnore;
        result.totalPointCount = samplePoints.Length;
        result.pointKind = pointKind;
        MeasureMarkerVisibility(samplePoints, targetFeatureToIgnore, out result.inFovCount,
            out result.visibleCount, out plan.minimumDistance, out plan.nearestBlockerM, out plan.nearestBlocker, batch, plan);
        MeasureProjectedTargetArea(targetRenderers, plan, batch);
        MeasureSunVisibility(sunDirection, plan, batch);
        return plan;
    }

    private SpatialSensorTelemetry FinishCalculation(Calculation plan)
    {
        SpatialSensorTelemetry result = plan.result;
        result.visibleRatio = result.inFovCount == 0 ? 0 : (float)result.visibleCount / result.inFovCount;
        result.targetAreaInFovRatio = plan.totalArea <= 0 ? 0 : plan.areaInFov / plan.totalArea;
        result.visibleTargetAreaRatio = plan.totalArea <= 0 ? 0 : plan.visibleArea / plan.totalArea;
        if (result.inFovCount > 0)
        {
            if (result.visibleCount == result.inFovCount) { result.status = "Visible"; result.recommendation = "当前视线正常"; }
            else if (result.visibleCount == 0) { result.status = "FullyBlocked"; result.recommendation = "调整航天器姿态或机械臂避开遮挡"; }
            else { result.status = "PartiallyBlocked"; result.recommendation = "调整姿态或机构以提高目标可见率"; }
        }
        result.blockers = new List<SpatialBlockerData>(plan.blockers.Values).ToArray();
        float cosine = Mathf.Clamp(Vector3.Dot(transform.forward.normalized, plan.sunDirection.normalized), -1, 1);
        result.sunIncidenceDeg = Mathf.Acos(cosine) * Mathf.Rad2Deg;
        result.incidenceCosine = cosine;
        result.illuminationAvailable = plan.sunDirection.sqrMagnitude > 0.5f;
        if (result.sunSampleCount > 0)
        {
            // Equal-distance CAD surfaces can be returned in a different order by PhysX.
            plan.sunBlockers.Sort(StringComparer.Ordinal);
            result.sunBlockerIds = plan.sunBlockers.ToArray();
        }
        result.sunOcclusionRatio = result.sunSampleCount == 0 ? 0
            : 1f - (float)result.sunVisibleSampleCount / result.sunSampleCount;
        result.sunVisibleFraction = 1f - result.sunOcclusionRatio;
        result.normalizedIllumination = plan.earthShadow ? 0 : Mathf.Max(0, cosine) * result.sunVisibleFraction;
        result.illuminationReason = plan.earthShadow ? "earthShadow" : cosine <= 0 ? "behindEntrance"
            : result.sunVisibleFraction <= 0 ? "structureShadow" : "direct";
        result.occlusionDistanceAvailable = !float.IsPositiveInfinity(plan.nearestBlockerM);
        if (result.occlusionDistanceAvailable) result.occlusionDistanceM = plan.nearestBlockerM;
        float angle = MeasureOcclusionAngle(plan.markerPoints, plan.markerIgnore,
            result.inFovCount, plan.nearestBlockerM, plan.nearestBlocker, 90, out var anglePart);
        result.occlusionAngleAvailable = !float.IsPositiveInfinity(angle);
        if (result.occlusionAngleAvailable) result.occlusionAngleDeg = angle;
        var warnings = new List<SpatialWarningCondition>(3);
        if (DistanceWarning(plan.nearestBlockerM))
            warnings.Add(SpatialWarningCondition.Distance(plan.nearestBlockerM, configuration.occlusionDistanceThresholdM, 0, plan.nearestBlocker));
        if (AngleWarning(angle))
            warnings.Add(SpatialWarningCondition.Angle(angle, configuration.occlusionAngleThresholdDeg, 0, anglePart));
        if (IlluminationWarning(result.illuminationAvailable ? result.normalizedIllumination : 0))
            warnings.Add(SpatialWarningCondition.Illumination(result.normalizedIllumination, configuration.warningThreshold, 0));
        result.warning = warnings.Count > 0;
        if (result.warning) result.warningConditions = warnings.ToArray();
        frustumDistance = plan.minimumDistance;
        result.installationPoint = installationPoint != null ? installationPoint.position : transform.position;
        result.configuredOpticalCenter = transform.position;
        result.installationPath = installationPoint != null ? installationPoint.parent.name + "/" + installationPoint.name : "";
        result.opticalCenter = sensorCamera != null ? sensorCamera.transform.position : transform.position;
        result.installationToCameraErrorM = Vector3.Distance(result.installationPoint, result.opticalCenter);
        return result;
    }

    internal bool DistanceWarning(float distanceM) => configuration.warningEnabled &&
        configuration.occlusionDistanceThresholdM > 0 && distanceM < configuration.occlusionDistanceThresholdM;

    internal bool AngleWarning(float angleDeg) => configuration.warningEnabled &&
        configuration.occlusionAngleThresholdDeg > 0 && angleDeg < configuration.occlusionAngleThresholdDeg;

    internal bool IlluminationWarning(float illumination) => configuration.warningEnabled &&
        configuration.warningThreshold >= 0 && illumination > configuration.warningThreshold;

    public Vector2Int CountOcclusion(Vector3[] samplePoints, Transform ignoredGeometry)
    {
        MeasureMarkerVisibility(samplePoints, ignoredGeometry, out int inView, out int visible, out _, out _, out _);
        return new Vector2Int(inView, inView - visible);
    }

    internal Vector2Int ForecastOcclusion(Vector3[] points, Transform ignore, out float nearestBlockerM, out float angleDeg,
        out SpatialOccluderIdentity distancePart, out SpatialOccluderIdentity anglePart)
    {
        MeasureMarkerVisibility(points, ignore, out int inView, out int visible, out _, out nearestBlockerM, out distancePart);
        anglePart = null;
        angleDeg = configuration.warningEnabled && configuration.occlusionAngleThresholdDeg > 0
            ? MeasureOcclusionAngle(points, ignore, inView, nearestBlockerM, distancePart,
                configuration.occlusionAngleThresholdDeg, out anglePart)
            : float.PositiveInfinity;
        return new Vector2Int(inView, inView - visible);
    }

    private bool IsPointInFov(Vector3 point, Vector2 tangent)
    {
        // Optical coordinates use metres and share the cone's orientation, independent of mount scale.
        Vector3 local = transform.InverseTransformDirection(point - transform.position);
        if (local.z <= 0) return false;
        float x = local.x / (local.z * tangent.x);
        float y = local.y / (local.z * tangent.y);
        return x * x + y * y <= 1f;
    }

    private float MeasureOcclusionAngle(Vector3[] points, Transform ignore, int inView, float nearestBlockerM,
        SpatialOccluderIdentity distancePart, float limitDeg, out SpatialOccluderIdentity anglePart)
    {
        anglePart = null;
        if (inView == 0) return float.PositiveInfinity;
        if (!float.IsPositiveInfinity(nearestBlockerM))
        {
            anglePart = distancePart;
            return 0;
        }
        if (OcclusionEdges == null) return float.PositiveInfinity;
        Vector2 tangent = ViewTangents();
        Vector3 origin = transform.position;
        float minimum = float.PositiveInfinity;
        foreach (Vector3 point in points)
        {
            if (!IsPointInFov(point, tangent)) continue;
            float angle = OcclusionEdges.Measure(origin, point - origin, ignore, Mathf.Min(minimum, limitDeg), out var part);
            RetainNearest(angle, part, ref minimum, ref anglePart);
        }
        return minimum;
    }

    internal static void RetainNearest(float value, SpatialOccluderIdentity part, ref float minimum,
        ref SpatialOccluderIdentity nearest)
    {
        // Keep the original minimum. Break ties only for presentation.
        if (value < minimum || (value == minimum && part != null &&
            (nearest == null || string.CompareOrdinal(part.partId, nearest.partId) < 0)))
            nearest = part;
        minimum = Mathf.Min(minimum, value);
    }

    private void MeasureMarkerVisibility(Vector3[] samplePoints, Transform targetFeatureToIgnore,
        out int inFovCount, out int visibleCount, out float minimumDistance, out float nearestBlockerM,
        out SpatialOccluderIdentity nearestBlocker, SpatialSensorRayBatch batch = null, Calculation plan = null)
    {
        Vector2 tangent = ViewTangents();
        minimumDistance = float.PositiveInfinity;
        nearestBlockerM = float.PositiveInfinity;
        nearestBlocker = null;
        inFovCount = 0;
        visibleCount = 0;
        foreach (Vector3 point in samplePoints)
        {
            if (!IsPointInFov(point, tangent)) continue;
            inFovCount++;
            Vector3 ray = point - transform.position;
            float distance = ray.magnitude;
            if (distance < 0.001f) { visibleCount++; continue; }
            if (distance < minimumDistance) minimumDistance = distance;
            if (ForecastRay != null)
            {
                Vector3 endpoint = transform.position + ray / distance * Mathf.Max(0, distance - SpatialOcclusionEdges.TargetRayMarginM);
                float hitM = ForecastRay(transform.position, endpoint, targetFeatureToIgnore, false, out var hitPart);
                if (float.IsPositiveInfinity(hitM)) visibleCount++;
                else RetainNearest(hitM, hitPart, ref nearestBlockerM, ref nearestBlocker);
                continue;
            }
            if (batch != null)
            {
                batch.Add(transform.position, ray / distance, Mathf.Max(0, distance - SpatialOcclusionEdges.TargetRayMarginM), targetFeatureToIgnore,
                          SpatialSensorRayBatch.Kind.Marker, 0, plan);
                continue;
            }
            SpatialOccluderIdentity firstBlocker = FindFirstIdentityBlocker(
                transform.position, point, distance, targetFeatureToIgnore, out float hitDistanceM);
            if (firstBlocker == null) visibleCount++;
            else
            {
                if (plan != null) AddBlocker(plan.blockers, firstBlocker);
                RetainNearest(hitDistanceM, firstBlocker, ref nearestBlockerM, ref nearestBlocker);
            }
        }

    }

    /// <summary>
    /// 用 Renderer 的世界轴对齐包围盒和格点，近似估计目标总投影面积、视场内面积和无遮挡面积。
    /// 每个盒面格点的权重 = 面积/16 × max(0, 面法线·朝传感器单位向量)；背向的面没有正投影贡献。
    /// 对小于等于 1e-6 的面或权重跳过；包围盒面代替真实网格表面，所以这是几何近似，不是精确网格面积。
    /// 面积比例分母无贡献时设为 0。
    /// </summary>
    private void MeasureProjectedTargetArea(Renderer[] targetRenderers, Calculation plan, SpatialSensorRayBatch batch)
    {
        SpatialSensorTelemetry result = plan.result;
        Vector2 tangent = ViewTangents();
        Vector3[] unitAxes = { Vector3.right, Vector3.up, Vector3.forward };

        foreach (Renderer renderer in SelectProjectedAreaRenderers(targetRenderers))
        {
                
                Bounds bounds = renderer.bounds;
                Vector3 size = bounds.size;
                Vector3 toSensor = (transform.position - bounds.center).normalized;
                for (int normalAxis = 0; normalAxis < 3; normalAxis++)
                {
                    int uAxis = (normalAxis + 1) % 3;
                    int vAxis = (normalAxis + 2) % 3;
                    float faceArea = Axis(size, uAxis) * Axis(size, vAxis);
                    if (faceArea <= 0.000001f) continue;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        Vector3 faceNormal = unitAxes[normalAxis] * sign;
                        float projectedWeight = faceArea * Mathf.Max(0, Vector3.Dot(faceNormal, toSensor));
                        if (projectedWeight <= 0.000001f) continue;
                        float sampleWeight = projectedWeight
                            / (ProjectedAreaGridResolution * ProjectedAreaGridResolution);
                        for (int u = 0; u < ProjectedAreaGridResolution; u++)
                        for (int v = 0; v < ProjectedAreaGridResolution; v++)
                        {
                            Vector3 point = bounds.center;
                            SetAxis(ref point, normalAxis, Axis(bounds.center, normalAxis)
                                + sign * Axis(bounds.extents, normalAxis));
                            SetAxis(ref point, uAxis, Axis(bounds.min, uAxis)
                                + (u + 0.5f) * Axis(size, uAxis) / ProjectedAreaGridResolution);
                            SetAxis(ref point, vAxis, Axis(bounds.min, vAxis)
                                + (v + 0.5f) * Axis(size, vAxis) / ProjectedAreaGridResolution);

                            plan.totalArea += sampleWeight;
                            result.targetProjectedAreaSampleCount++;
                            if (!IsPointInFov(point, tangent)) continue;
                            plan.areaInFov += sampleWeight;
                            result.targetAreaInFovSampleCount++;
                            Vector3 origin = transform.position;
                            Vector3 ray = point - origin;
                            float distance = ray.magnitude;
                            if (batch != null)
                                batch.Add(origin, distance < 0.001f ? Vector3.forward : ray / distance, Mathf.Max(0, distance - SpatialOcclusionEdges.TargetRayMarginM), renderer.transform,
                                          SpatialSensorRayBatch.Kind.Area, sampleWeight, plan);
                            else
                            {
                                SpatialOccluderIdentity blocker = FindFirstIdentityBlocker(origin, point, distance, renderer.transform, out _);
                                plan.Accept(SpatialSensorRayBatch.Kind.Area, sampleWeight, null, blocker, float.PositiveInfinity);
                            }
                        }
                    }
                }
        }

    }

    /// <summary>
    /// 为投影估算挑选有限数量、从传感器方向看投影较大的 Renderer。
    /// 跳过空、禁用、未激活或几乎没有包围盒尺寸的对象；只接受 MeshRenderer 与 SkinnedMeshRenderer。
    /// 按包围盒三个投影面的加权尺度排分，最多保留 8 个；这是性能上限而非模型里的总零件数。
    /// </summary>
    private List<Renderer> SelectProjectedAreaRenderers(Renderer[] targetRenderers)
    {
        List<Renderer> selected = new List<Renderer>(ProjectedAreaMaxRenderers);
        List<float> scores = new List<float>(ProjectedAreaMaxRenderers);
        if (targetRenderers == null) return selected;
        foreach (Renderer renderer in targetRenderers)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                || (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))) continue;
            Vector3 size = renderer.bounds.size;
            if (size.sqrMagnitude < 0.000001f) continue;
            Vector3 direction = (transform.position - renderer.bounds.center).normalized;
            float score = size.y * size.z * Mathf.Abs(direction.x)
                        + size.x * size.z * Mathf.Abs(direction.y)
                        + size.x * size.y * Mathf.Abs(direction.z);
            int insertAt = 0;
            while (insertAt < scores.Count && scores[insertAt] >= score) insertAt++;
            if (insertAt >= ProjectedAreaMaxRenderers) continue;
            selected.Insert(insertAt, renderer);
            scores.Insert(insertAt, score);
            if (selected.Count > ProjectedAreaMaxRenderers)
            {
                selected.RemoveAt(selected.Count - 1);
                scores.RemoveAt(scores.Count - 1);
            }
        }
        return selected;
    }

    private static void AddBlocker(Dictionary<string, SpatialBlockerData> destination, SpatialOccluderIdentity hit)
    {
        // 同名的参考模型能同时装到两器上，归属取自命中实例的父层级。
        SpatialCraftAssembly owner = hit.GetComponentInParent<SpatialCraftAssembly>();
        string key = owner == null ? hit.partId : owner.GetInstanceID() + ":" + hit.partId;
        if (destination.ContainsKey(key)) return;
        destination.Add(key, new SpatialBlockerData { partId = hit.partId, displayName = hit.displayName,
            partName = hit.partName, category = hit.category, ownerCraftId = owner != null ? owner.craftId : "" });
    }

    /// <summary>
    /// 沿传感器到目标点的线段查最近的、带遮挡身份标签的物体。
    /// 距离小于 0.001 米不查；射线长度在目标前截去 0.03 米，避免射到目标表面本身；触发器排除。
    /// RaycastAll 命中先按距离排序，忽略目标自身及子物体；无标签碰撞体会继续略过，直到有身份标签的遮挡物或射线到头。
    /// </summary>
    private SpatialOccluderIdentity FindFirstIdentityBlocker(Vector3 origin, Vector3 point, float distance,
                                                             Transform ignoredGeometry, out float hitDistanceM)
    {
        hitDistanceM = float.PositiveInfinity;
        if (distance < 0.001f) return null;
        SpatialSensorRayBatch.CastSerial(origin, (point - origin) / distance, Mathf.Max(0, distance - SpatialOcclusionEdges.TargetRayMarginM),
            SpatialSensorRayBatch.Kind.Marker, ignoredGeometry, out SpatialOccluderIdentity identity, out hitDistanceM);
        return identity;
    }

    private static float Axis(Vector3 vector, int axis)
    {
        return axis == 0 ? vector.x : axis == 1 ? vector.y : vector.z;
    }

    private static void SetAxis(ref Vector3 vector, int axis, float value)
    {
        if (axis == 0) vector.x = value;
        else if (axis == 1) vector.y = value;
        else vector.z = value;
    }

    /// <summary>
    /// 以太阳圆盘中心和圆周样点发射射线，粗略估算太阳能否直达传感器。
    /// 若向日向量太短（长度平方不大于 1e-6）不发射射线；参考轴阈值 0.9 用来避免叉积接近零。
    /// 圆盘角半径取 0.2666°，共用 1 个中心点和 8 个圆周点。每个点取最近的任意碰撞体，不要求遮挡体带身份标签。
    /// 遮挡率 = 1 − 可见样点数 / 总样点数；零方向提前返回，此时没有样点。
    /// </summary>
    private void MeasureSunVisibility(Vector3 sunDirection, Calculation plan, SpatialSensorRayBatch batch)
    {
        SpatialSensorTelemetry result = plan.result;
        if (sunDirection.sqrMagnitude <= 0.000001f) return;
        plan.result.sunSampleCount = SunDiskRingSamples + 1;
        foreach (Vector3 direction in SunDiskRays(sunDirection.normalized))
        {
            Vector3 origin = transform.position + direction * 0.05f;
            if (batch != null)
                batch.Add(origin, direction, 10000f, null, SpatialSensorRayBatch.Kind.Sun, 0, plan);
            else
            {
                Collider blocker = SpatialSensorRayBatch.CastSerial(origin, direction, 10000f,
                    SpatialSensorRayBatch.Kind.Sun, null, out _, out _);
                plan.Accept(SpatialSensorRayBatch.Kind.Sun, 0, blocker, null, float.PositiveInfinity);
            }
        }
    }

    internal float ForecastIllumination(Vector3 sun, bool earthShadow)
    {
        if (!configuration.warningEnabled || configuration.warningThreshold >= 1 || earthShadow) return 0;
        float cosine = Mathf.Clamp01(Vector3.Dot(transform.forward.normalized, sun));
        if (cosine <= configuration.warningThreshold) return 0;
        int blocked = 0;
        foreach (Vector3 direction in SunDiskRays(sun))
        {
            Vector3 origin = transform.position + direction * 0.05f;
            if (!float.IsPositiveInfinity(ForecastRay(origin, origin + direction * 10000f, null, true, out _))) blocked++;
        }
        return cosine * (1f - (float)blocked / (SunDiskRingSamples + 1));
    }

    private static IEnumerable<Vector3> SunDiskRays(Vector3 sun)
    {
        yield return sun;
        Vector3 reference = Mathf.Abs(Vector3.Dot(sun, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
        Vector3 tangent = Vector3.Cross(sun, reference).normalized;
        Vector3 bitangent = Vector3.Cross(sun, tangent).normalized;
        float diskRadius = Mathf.Tan(SunAngularRadiusDeg * Mathf.Deg2Rad);
        for (int i = 0; i < SunDiskRingSamples; i++)
        {
            float angle = i * Mathf.PI * 2 / SunDiskRingSamples;
            Vector3 offset = tangent * Mathf.Cos(angle) + bitangent * Mathf.Sin(angle);
            yield return (sun + offset * diskRadius).normalized;
        }
    }

    private static float Value(float[] values, int index)
    {
        return values != null && values.Length > index ? values[index] : 0;
    }
}
