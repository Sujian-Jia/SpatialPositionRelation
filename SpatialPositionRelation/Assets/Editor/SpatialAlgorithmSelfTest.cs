using System;
using System.Reflection;
using System.IO;
using System.Linq;
using UnityEditor.SceneManagement;
using UnityEditor;
using UnityEngine;

public static class SpatialAlgorithmSelfTest
{
    /// <summary>
    /// 这是项目已有的编辑器自检入口，用临时传感器、目标和遮挡物调用实际几何方法。
    /// MenuItem 使它出现在 Unity 编辑器菜单；正常运行时的调用入口在 SpatialSimulationBase。
    /// </summary>
    [MenuItem("Spatial Demo/Run Occlusion Algorithm Checks")]
    public static void RunBatch()
    {
        GameObject sensorObject = new GameObject("AlgorithmTestSensor");
        GameObject targetObject = new GameObject("AlgorithmTestTarget");
        GameObject blockerObject = null;
        try
        {
            SpatialSensorView sensor = sensorObject.AddComponent<SpatialSensorView>();
            sensor.sensorId = "TEST-SENSOR";
            sensor.configuration = new SpatialSensorConfig {
                id = "TEST-SENSOR", enabled = true, horizontalFovDeg = 30, verticalFovDeg = 30,
                warningEnabled = false, localPositionM = new[] { 0f, 0f, 0f }, localEulerDeg = new[] { 0f, 0f, 0f }
            };
            Vector3[] points = { new Vector3(-0.6f, 0, 8), new Vector3(0.6f, 0, 8) };
            Physics.SyncTransforms();

            SpatialSensorTelemetry result = sensor.Calculate(targetObject.transform,
                new[] { new Vector3(8, 0, 8) }, Vector3.right, false, Quaternion.identity, 1);
            Require(result.status == "OutOfFov", "OutOfFov", result.status);

            result = sensor.Calculate(targetObject.transform, points, Vector3.right, false, Quaternion.identity, 2);
            Require(result.status == "Visible" && result.visibleRatio == 1, "Visible", result.status);

            blockerObject = CreateBlocker("TargetDockingCollider", Vector3.forward * 4,
                                          new Vector3(4, 4, 0.5f), "TARGET_DOCK", "目标对接机构");
            Physics.SyncTransforms();
            result = sensor.Calculate(targetObject.transform, points, Vector3.right, false, Quaternion.identity, 2,
                                      targetFeatureToIgnore: blockerObject.transform);
            Require(result.status == "Visible" && result.blockers.Length == 0,
                    "TargetDockingNotOccluder", result.status + " blockers=" + result.blockers.Length);
            UnityEngine.Object.DestroyImmediate(blockerObject);
            blockerObject = null;

            blockerObject = CreateBlocker("PartialArmBlocker", new Vector3(-0.3f, 0, 4), new Vector3(0.24f, 0.5f, 0.5f),
                                          "ARM_LINK_2", "机械臂连杆 2");
            Physics.SyncTransforms();
            bool directHit = Physics.Raycast(new Vector3(-0.3f, 0, 0), Vector3.forward, out RaycastHit probeHit,
                                              8, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Debug.Log("SPATIAL_PHYSICS_PROBE hit=" + directHit + " collider="
                      + (directHit ? probeHit.collider.name : "none") + " blocker=" + blockerObject.transform.position);
            Require(directHit && probeHit.collider.gameObject == blockerObject, "PhysicsProbe",
                    directHit ? probeHit.collider.name : "no hit");
            result = sensor.Calculate(targetObject.transform, points, Vector3.right, false, Quaternion.identity, 3);
            Require(result.status == "PartiallyBlocked" && result.visibleCount == 1,
                    "PartiallyBlocked", result.status + " visible=" + result.visibleCount);
            Require(result.blockers.Length == 1 && result.blockers[0].partId == "ARM_LINK_2",
                    "BlockerIdentity", result.blockers.Length == 0 ? "none" : result.blockers[0].partId);

            UnityEngine.Object.DestroyImmediate(blockerObject);
            blockerObject = CreateBlocker("FullPanelBlocker", Vector3.forward * 4, new Vector3(8, 8, 0.5f),
                                          "SOLAR_ARRAY_1", "太阳翼 1");
            Physics.SyncTransforms();
            result = sensor.Calculate(targetObject.transform, points, Vector3.right, false, Quaternion.identity, 4);
            Require(result.status == "FullyBlocked" && result.visibleRatio == 0, "FullyBlocked", result.status);
            UnityEngine.Object.DestroyImmediate(blockerObject);
            blockerObject = null;

            VerifyProjectedTargetArea(sensor, targetObject);
            VerifyLightWarning(sensor, targetObject);
            VerifyWarningDistance(sensor, targetObject);
            VerifyWarningAngle(sensor, targetObject);
            VerifyFrustumOpticalFrame();
            VerifyOrbitAndCoordinateAdapter();
            VerifyConeAdmission(sensor, targetObject);
            Debug.Log("SPATIAL_ALGORITHM_TESTS_OK fov=pass visible=pass targetExclusion=pass targetArea=pass partialBlock=pass fullBlock=pass identity=pass orbit=pass axisAdapter=pass lightWarning=pass sunOcclusion=pass warningDistance=pass warningAngle=pass warningStrictEdges=pass multipleWarningConditions=pass opticalFrame=pass");
        }
        finally
        {
            if (blockerObject != null) UnityEngine.Object.DestroyImmediate(blockerObject);
            UnityEngine.Object.DestroyImmediate(sensorObject);
            UnityEngine.Object.DestroyImmediate(targetObject);
        }
    }

    // Batch evidence collection. A real native session and the demo's Transform bindings are used.
    // Single-sample stepping is isolated here because the application's normal TCP output is throttled.
    public static void RecordNativeJointTrace()
    {
        string output = Environment.GetEnvironmentVariable("SPATIAL_JOINT_TRACE_PATH");
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException("Set SPATIAL_JOINT_TRACE_PATH for the batch trace.");
        EditorSceneManager.OpenScene("Assets/Scenes/SpatialDemo.unity");
        var simulation = UnityEngine.Object.FindObjectOfType<SpatialSimulation>();
        var station = simulation.craft.Single(craft => craft.craftId == SpatialDynamicsAdapter.StationId);
        var visitor = simulation.craft.Single(craft => craft.craftId == SpatialDynamicsAdapter.VisitorId);
        using var adapter = new SpatialDynamicsAdapter(station, visitor);
        using var trace = new StreamWriter(output);
        double sampleSeconds = SpatialDynamicsAdapter.SampleSeconds;
        int sampleCount = (int)Math.Round(SpatialDynamicsAdapter.EndTime / sampleSeconds);
        int count = 0;
        for (int index = 0; index <= sampleCount; index++)
        {
            if (index != 0)
            {
                bool ready = adapter.Advance(sampleSeconds, 1);
                while (!ready) ready = adapter.Advance(0, 1);
                adapter.Apply();
            }
            double time = adapter.TimeSec;
            if ((int)Math.Round(time / sampleSeconds) != index)
                throw new InvalidOperationException($"Missing Unity sample {index}; module time is {time:R} s.");
            var sample = new SpatialTelemetryMessage {
                seq = index + 1, dynamics = adapter.Telemetry(), jointsDeg = adapter.JointDegrees
            };
            trace.WriteLine(JsonUtility.ToJson(sample));
            count++;
        }
        Debug.Log($"SPATIAL_JOINT_TRACE_OK samples={count} throughSec={adapter.TimeSec:R}");
    }

    private static void VerifyConeAdmission(SpatialSensorView sensor, GameObject target)
    {
        sensor.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var area = GameObject.CreatePrimitive(PrimitiveType.Cube);
        try
        {
            var forecast = typeof(SpatialSensorViewBase).GetMethod("ForecastOcclusion",
                BindingFlags.Instance | BindingFlags.NonPublic);
            bool allPassed = true;
            foreach (float horizontal in new[] { 32f, 55f })
            {
                const float vertical = 32f;
                float x = Mathf.Tan(horizontal * Mathf.Deg2Rad * 0.5f);
                float y = Mathf.Tan(vertical * Mathf.Deg2Rad * 0.5f);
                sensor.configuration = new SpatialSensorConfig {
                    enabled = true, horizontalFovDeg = horizontal, verticalFovDeg = vertical,
                    warningEnabled = true, occlusionAngleThresholdDeg = 20
                };
                area.transform.position = new Vector3(0.8f * x, 0.8f * y, 1);
                area.transform.localScale = Vector3.one * (0.01f * y);
                Physics.SyncTransforms();
                Renderer[] renderers = { area.GetComponent<Renderer>() };
                void Check(string label, Vector3 point, bool expectedInView)
                {
                    Vector3[] markers = { point };
                    var live = sensor.Calculate(target.transform, markers, Vector3.zero, false,
                        Quaternion.identity, 1, targetRenderers: renderers);
                    object[] arguments = { markers, null, 0f, 0f, null, null };
                    var predicted = (Vector2Int)forecast.Invoke(sensor, arguments);
                    int expected = expectedInView ? 1 : 0;
                    float predictedAngle = (float)arguments[3];
                    bool angleSkipped = !live.occlusionAngleAvailable && float.IsPositiveInfinity(predictedAngle);
                    bool passed = live.inFovCount == expected && predicted.x == expected &&
                        live.targetProjectedAreaSampleCount > 0 && live.targetAreaInFovSampleCount == 0 &&
                        (expectedInView || angleSkipped);
                    Debug.Log($"SPATIAL_CONE_ADMISSION horizontalDeg={horizontal:R} verticalDeg={vertical:R} " +
                        $"point={label} metres=({point.x:R},{point.y:R},{point.z:R}) expected={expected} " +
                        $"live={live.inFovCount} forecast={predicted.x} angleSkipped={angleSkipped} " +
                        $"area={live.targetAreaInFovSampleCount}/{live.targetProjectedAreaSampleCount} " +
                        $"areaRatio={live.targetAreaInFovRatio:R} passed={passed}");
                    allPassed &= passed;
                }

                Check("inside", new Vector3(0.45f * x, 0.55f * y, 1), true);
                Check("horizontal-boundary", new Vector3(x, 0, 1), true);
                Check("vertical-boundary", new Vector3(0, y, 1), true);
                foreach (int signX in new[] { -1, 1 })
                foreach (int signY in new[] { -1, 1 })
                    Check($"outside-corner-{signX}-{signY}", new Vector3(signX * 0.8f * x, signY * 0.8f * y, 1), false);
                Check("behind", Vector3.back, false);
            }
            Require(allPassed, "ConeAdmission", "live/forecast markers and projected corner area");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(area);
        }
    }

    private static void VerifyProjectedTargetArea(SpatialSensorView sensor, GameObject target)
    {
        sensor.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        sensor.configuration = new SpatialSensorConfig {
            id = "TEST-AREA", enabled = true, horizontalFovDeg = 40, verticalFovDeg = 40,
            warningEnabled = false
        };
        GameObject targetModel = GameObject.CreatePrimitive(PrimitiveType.Cube);
        GameObject areaBlocker = null;
        try
        {
            targetModel.transform.SetPositionAndRotation(new Vector3(3.5f, 0, 10), Quaternion.identity);
            targetModel.transform.localScale = new Vector3(4, 2, 1);
            Renderer[] renderers = { targetModel.GetComponent<Renderer>() };
            SpatialOccluderIdentity targetIdentity = targetModel.AddComponent<SpatialOccluderIdentity>();
            targetIdentity.partId = "TEST_TARGET_SURFACE";
            targetIdentity.displayName = "测试目标表面";
            Vector3[] dockingPoints = { new Vector3(0, 0, 10) };
            Physics.SyncTransforms();
            SpatialSensorTelemetry result = sensor.Calculate(target.transform, dockingPoints, Vector3.forward,
                false, Quaternion.identity, 9, null, renderers, "ACTIVE_TARGET", "SpaceStation");
            Require(result.targetProjectedAreaSampleCount > 0, "TargetAreaSamples", result.targetProjectedAreaSampleCount.ToString());
            Require(result.targetAreaInFovRatio > 0.35f && result.targetAreaInFovRatio < 0.75f,
                    "PartialTargetAreaInFov", result.targetAreaInFovRatio.ToString("F3"));
            Require(!Array.Exists(result.blockers, item => item.partId == "TEST_TARGET_SURFACE"),
                    "TargetSurfaceNotSelfOccluder", result.blockers.Length.ToString());

            areaBlocker = CreateBlocker("ProjectedAreaBlocker", new Vector3(0.8f, 0, 5),
                                        new Vector3(1, 3, 0.5f), "AREA_BLOCKER", "投影面积遮挡板");
            Physics.SyncTransforms();
            result = sensor.Calculate(target.transform, dockingPoints, Vector3.forward,
                false, Quaternion.identity, 10, null, renderers, "ACTIVE_TARGET", "SpaceStation");
            Require(result.visibleTargetAreaRatio < result.targetAreaInFovRatio,
                    "TargetVisibleAreaReducedByOcclusion",
                    result.visibleTargetAreaRatio.ToString("F3") + "/" + result.targetAreaInFovRatio.ToString("F3"));
            Require(Array.Exists(result.blockers, item => item.partId == "AREA_BLOCKER"),
                    "TargetAreaBlockerIdentity", result.blockers.Length.ToString());
        }
        finally
        {
            if (areaBlocker != null) UnityEngine.Object.DestroyImmediate(areaBlocker);
            UnityEngine.Object.DestroyImmediate(targetModel);
        }
    }

    private static void VerifyLightWarning(SpatialSensorView sensor, GameObject target)
    {
        sensor.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        sensor.configuration = new SpatialSensorConfig {
            id = "TEST-LIGHT", enabled = true, horizontalFovDeg = 40, verticalFovDeg = 40,
            warningEnabled = true, warningThreshold = 0.3f
        };
        Vector3[] points = { new Vector3(0, 0, 10) };
        SpatialSensorTelemetry result = sensor.Calculate(target.transform, points, Vector3.forward,
                                                          false, Quaternion.identity, 5);
        Require(result.warning && Mathf.Abs(result.normalizedIllumination - 1) < 0.001f,
                "LightWarningAboveThreshold", result.normalizedIllumination.ToString("F3"));
        Require(result.sunSampleCount == 9 && result.sunOcclusionRatio == 0,
                "UnobstructedSolarDisk", result.sunVisibleSampleCount + "/" + result.sunSampleCount);
        Require(result.warningConditions.Length == 1 && result.warningConditions[0].kind == "illumination" &&
                !string.IsNullOrEmpty(result.warningConditions[0].direction),
                "LightWarningConditionAndDirection", result.recommendation);

        sensor.configuration.warningThreshold = 1;
        result = sensor.Calculate(target.transform, points, Vector3.forward, false, Quaternion.identity, 6);
        Require(!result.warning && result.normalizedIllumination == 1,
                "LightWarningAtThreshold", result.normalizedIllumination.ToString("F3"));
        sensor.configuration.warningThreshold = 0.3f;
        Vector3 belowDirection = new Vector3(Mathf.Sqrt(1 - 0.299f * 0.299f), 0, 0.299f).normalized;
        result = sensor.Calculate(target.transform, points, belowDirection, false,
                                  Quaternion.identity, 7);
        Require(!result.warning && result.normalizedIllumination < 0.3f,
                "LightWarningBelowThreshold", result.normalizedIllumination.ToString("F3"));

        result = sensor.Calculate(target.transform, points, Vector3.forward, true, Quaternion.identity, 11);
        Require(result.normalizedIllumination == 0 && !result.warning,
                "EarthShadowDirectIlluminationZero", result.normalizedIllumination.ToString("F3"));

        GameObject solarBlocker = CreateBlocker("SolarDiskBlocker", new Vector3(0, 0, 4),
                                                new Vector3(0.01f, 0.2f, 0.2f),
                                                "SUN_TEST_BLOCKER", "太阳遮挡验证板");
        try
        {
            Physics.SyncTransforms();
            result = sensor.Calculate(target.transform, points, Vector3.forward, false, Quaternion.identity, 12);
            Require(result.sunOcclusionRatio > 0 && result.sunOcclusionRatio < 1,
                    "PartialSolarDiskOcclusion", result.sunOcclusionRatio.ToString("F3"));
            Require(Mathf.Abs(result.normalizedIllumination - (1 - result.sunOcclusionRatio)) < 0.001f,
                    "IlluminationIncludesUnobstructedFraction", result.normalizedIllumination.ToString("F3"));
            Require(Array.Exists(result.sunBlockerIds, id => id == "SUN_TEST_BLOCKER"),
                    "SolarBlockerIdentity", string.Join(",", result.sunBlockerIds));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(solarBlocker);
        }
    }

    private static void VerifyWarningAngle(SpatialSensorView sensor, GameObject target)
    {
        var configuration = sensor.configuration;
        configuration.warningEnabled = true;
        configuration.warningThreshold = 0;
        configuration.occlusionDistanceThresholdM = 9;
        configuration.occlusionAngleThresholdDeg = 20;
        var blocker = CreateBlocker("AngleTestBlocker", new Vector3(1.25f, 0, 4.75f),
            new Vector3(0.5f, 2, 0.5f), "ANGLE_BLOCKER", "角度测试遮挡体");
        var craftObject = new GameObject("AngleTestCraft");
        var craft = craftObject.AddComponent<SpatialCraftAssembly>();
        blocker.transform.SetParent(craft.transform, true);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var property = typeof(SpatialSensorViewBase).GetProperty("OcclusionEdges", flags);
        var type = property.PropertyType;
        var points = new[] { Vector3.forward * 8 };
        SpatialSensorTelemetry Evaluate(Vector3[] samples, Transform ignore = null) => sensor.Calculate(
            target.transform, samples, Vector3.forward, false, Quaternion.identity, 1, targetFeatureToIgnore: ignore);
        void Bind()
        {
            var edges = Activator.CreateInstance(type, true);
            type.GetMethod("AddLiveCraft", flags).Invoke(edges, new object[] { craft });
            type.GetMethod("Seal", flags).Invoke(edges, null);
            property.SetValue(sensor, edges);
            Physics.SyncTransforms();
        }
        try
        {
            Bind();
            var result = Evaluate(points);
            float expected = Mathf.Atan2(1, 5) * Mathf.Rad2Deg;
            Require(result.status == "Visible" && result.occlusionAngleAvailable &&
                Mathf.Abs(result.occlusionAngleDeg - expected) < 0.0001f,
                "AngleUsesNearestProjectedEdge", result.occlusionAngleDeg.ToString("R"));
            Require(Array.Exists(result.warningConditions, item => item.kind == "occlusionAngle"),
                "AngleWarnsBeforeActualOcclusion", JsonUtility.ToJson(result));
            configuration.occlusionAngleThresholdDeg = result.occlusionAngleDeg;
            result = Evaluate(points);
            Require(!Array.Exists(result.warningConditions, item => item.kind == "occlusionAngle"),
                "AngleStrictAtThreshold", JsonUtility.ToJson(result));
            Require(!Evaluate(points, blocker.transform).occlusionAngleAvailable,
                "AngleTargetFeatureExcluded", "Target feature ignored");
            Require(!Evaluate(new[] { new Vector3(8, 0, 8) }).occlusionAngleAvailable,
                "AngleOutOfFovSkipped", "No samples in view");
            Require(!Evaluate(new[] { Vector3.forward * 4 }).occlusionAngleAvailable,
                "AngleGeometryBehindTargetExcluded", "Occluder past the ray range");
            // Shift the actual geometry into the line of sight; off-axis sun keeps full illumination.
            blocker.transform.localPosition = Vector3.forward * 4;
            Bind();
            configuration.occlusionAngleThresholdDeg = 20;
            result = sensor.Calculate(target.transform, points, new Vector3(0.5f, 0, 1).normalized,
                false, Quaternion.identity, 1);
            Require(result.occlusionAngleAvailable && result.occlusionAngleDeg == 0 && result.occlusionDistanceAvailable,
                "AngleBlockedIsZero", JsonUtility.ToJson(result));
            Require(result.warningConditions.Length == 3 && result.warningConditions[0].kind == "occlusionDistance" &&
                result.warningConditions[1].kind == "occlusionAngle" && result.warningConditions[2].kind == "illumination",
                "AngleWithDistanceAndLight", JsonUtility.ToJson(result));
            Debug.Log("SPATIAL_ANGLE_TEST analytic=" + expected + " strict=pass blocked=pass outOfFov=pass excluded=pass behind=pass simultaneous=pass");
        }
        finally
        {
            property.SetValue(sensor, null);
            configuration.warningEnabled = false;
            configuration.warningThreshold = 1;
            configuration.occlusionDistanceThresholdM = configuration.occlusionAngleThresholdDeg = 0;
            UnityEngine.Object.DestroyImmediate(craftObject);
            Physics.SyncTransforms();
        }
    }

    private static void VerifyWarningDistance(SpatialSensorView sensor, GameObject target)
    {
        var config = sensor.configuration;
        config.warningEnabled = true;
        config.occlusionDistanceThresholdM = 3.76f;
        config.warningThreshold = 0.3f;
        Vector3[] points = { Vector3.forward * 10 };
        var blocker = CreateBlocker("WarningDistanceBlocker", Vector3.forward * 4,
            new Vector3(0.3f, 0.3f, 0.5f), "WARN_TEST_PART", "预警验证件");
        try
        {
            Physics.SyncTransforms();
            SpatialSensorTelemetry Measure(Transform ignore = null) => sensor.Calculate(target.transform,
                points, new Vector3(1, 0, 1).normalized, false, Quaternion.identity, 13, targetFeatureToIgnore: ignore);
            var result = Measure();
            Require(result.occlusionDistanceAvailable && Mathf.Abs(result.occlusionDistanceM - 3.75f) < 0.00001f,
                "WarningDistanceIsRayHit", result.occlusionDistanceM.ToString("R"));
            Require(result.warning && result.warningConditions.Length == 2 &&
                result.warningConditions[0].kind == "occlusionDistance" && result.warningConditions[1].kind == "illumination",
                "MultipleWarningConditions", result.warningConditions.Length.ToString());
            config.occlusionDistanceThresholdM = result.occlusionDistanceM;
            result = Measure();
            Require(result.warningConditions.Length == 1 && result.warningConditions[0].kind == "illumination",
                "DistanceWarningAtThreshold", result.warningConditions.Length.ToString());
            config.occlusionDistanceThresholdM = 100;
            result = Measure(blocker.transform);
            Require(!result.occlusionDistanceAvailable && result.warningConditions.Length == 1 &&
                result.warningConditions[0].kind == "illumination", "NoEligibleDistanceHit", result.status);
            config.warningEnabled = false;
            result = Measure();
            Require(result.occlusionDistanceAvailable && !result.warning && result.warningConditions.Length == 0,
                "WarningsDisabled", result.status);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(blocker);
        }
    }

    private static void VerifyFrustumOpticalFrame()
    {
        var installation = new GameObject("FrustumTestInstallation");
        Mesh cone = null;
        try
        {
            Transform mount = installation.transform;
            mount.SetPositionAndRotation(new Vector3(2, -1, 3), Quaternion.Euler(25, 46, -15));
            mount.localScale = Vector3.one * 0.75f;
            var sensor = new GameObject("FrustumTestSensor").AddComponent<SpatialSensorView>();
            sensor.transform.SetParent(mount, false);
            var camera = new GameObject("FrustumTestCamera").AddComponent<Camera>();
            camera.transform.SetParent(sensor.transform, false);
            var surface = new GameObject("FrustumTestSurface");
            surface.transform.SetParent(camera.transform, false);
            sensor.sensorCamera = camera;
            sensor.frustumFilter = surface.AddComponent<MeshFilter>();
            sensor.frustumSurface = surface.AddComponent<MeshRenderer>();
            sensor.ShowRays = true;
            var config = new SpatialSensorConfig {
                id = "TEST-FRUSTUM", enabled = true, horizontalFovDeg = 32, verticalFovDeg = 32,
                localPositionM = new[] { 0.022f, 0f, 0.014f }, localEulerDeg = new[] { 12f, 27f, -13f }
            };
            sensor.ApplyConfiguration(config, mount, mount);

            const int segments = 64;
            const float expectedRangeM = 18;
            const float toleranceM = 0.0001f;
            void CheckShape(string label)
            {
                sensor.DrawFrustum();
                cone = sensor.frustumFilter.sharedMesh;
                Vector3[] vertices = cone.vertices;
                Require(vertices.Length == segments + 1 && cone.triangles.Length == segments * 3,
                    label + "OpenSurface", $"vertices={vertices.Length} triangles={cone.triangles.Length / 3}");

                Vector3 opticalCenter = camera.transform.position;
                Quaternion worldToOptics = Quaternion.Inverse(camera.transform.rotation);
                float horizontalRadius = expectedRangeM * Mathf.Tan(config.horizontalFovDeg * Mathf.Deg2Rad / 2);
                float verticalRadius = expectedRangeM * Mathf.Tan(config.verticalFovDeg * Mathf.Deg2Rad / 2);
                float apexError = Vector3.Distance(opticalCenter, surface.transform.TransformPoint(vertices[0]));
                float ringError = 0;
                for (int i = 0; i < segments; i++)
                {
                    float angle = 2 * Mathf.PI * i / segments;
                    var expected = new Vector3(horizontalRadius * Mathf.Cos(angle),
                        verticalRadius * Mathf.Sin(angle), expectedRangeM);
                    Vector3 opticalMetres = worldToOptics * (surface.transform.TransformPoint(vertices[i + 1]) - opticalCenter);
                    ringError = Mathf.Max(ringError, Vector3.Distance(expected, opticalMetres));
                }
                Vector3 expectedMountOffset = mount.rotation * new Vector3(0.022f, 0f, 0.014f);
                float mountError = Vector3.Distance(opticalCenter, mount.position + expectedMountOffset);
                float axisErrorDeg = Vector3.Angle(camera.transform.forward,
                    mount.rotation * Quaternion.Euler(12, 27, -13) * Vector3.forward);
                Require(sensor.frustumSurface.enabled && mountError < toleranceM && axisErrorDeg < 0.01f &&
                        apexError < toleranceM && ringError < toleranceM,
                    label + "OpticalFrame", $"rangeM={expectedRangeM:R} radiusM=({horizontalRadius:R},{verticalRadius:R}) " +
                    $"mountM={mountError:R} axisDeg={axisErrorDeg:R} apexM={apexError:R} ringM={ringError:R}");
                float expectedAspect = horizontalRadius / verticalRadius;
                Require(Mathf.Abs(camera.fieldOfView - config.verticalFovDeg) < 1e-5f &&
                        Mathf.Abs(camera.aspect - expectedAspect) < 1e-5f,
                    label + "CameraFov", $"verticalDeg={camera.fieldOfView:R} aspect={camera.aspect:R}");
            }

            CheckShape("CircularFrustum");
            config.horizontalFovDeg = 55;
            config.verticalFovDeg = 32;
            sensor.ApplyConfiguration(config, mount, mount);
            CheckShape("EllipticalFrustum");
            mount.SetPositionAndRotation(new Vector3(-2, 4, 5), Quaternion.Euler(-30, 15, 61));
            CheckShape("MovingEllipticalFrustum");
            sensor.ShowRays = false;
            sensor.DrawFrustum();
            Require(!sensor.frustumSurface.enabled, "FrustumToggleOff", sensor.frustumSurface.enabled.ToString());
        }
        finally
        {
            if (cone != null) UnityEngine.Object.DestroyImmediate(cone);
            UnityEngine.Object.DestroyImmediate(installation);
        }
    }

    private static void VerifyOrbitAndCoordinateAdapter()
    {
        GameObject root = new GameObject("AlgorithmTestSimulation");
        try
        {
            SpatialSimulation simulation = root.AddComponent<SpatialSimulation>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo stateField = typeof(SpatialSimulationBase).GetField("state", flags);
            FieldInfo positionField = typeof(SpatialSimulationBase).GetField("orbitPositionKm", flags);
            FieldInfo sunField = typeof(SpatialSimulationBase).GetField("sunDirection", flags);
            MethodInfo updateMethod = typeof(SpatialSimulationBase).GetMethod("UpdateSolarGeometry", flags);
            if (stateField == null || positionField == null || sunField == null || updateMethod == null)
                throw new InvalidOperationException("Orbital test could not resolve simulation members.");

            stateField.SetValue(simulation, new SpatialStateMessage {
                orbit = new SpatialOrbit {
                    altitudeKm = 600, eccentricity = 0, inclinationDeg = 0, raanDeg = 0,
                    argPeriapsisDeg = 0, meanAnomalyDeg = 0, epochUtc = "2000-01-01T12:00:00Z"
                }
            });
            updateMethod.Invoke(simulation, new object[] { 0f });
            Vector3 position = (Vector3)positionField.GetValue(simulation);
            Require(Mathf.Abs(position.x - 6978.137f) < 0.02f && Mathf.Abs(position.y) < 0.01f
                    && Mathf.Abs(position.z) < 0.01f,
                    "CircularOrbitPosition", position.ToString("F3"));

            Vector3 sun = (Vector3)sunField.GetValue(simulation);
            Vector3 expectedSun = new Vector3(0.179f, -0.391f, -0.903f);
            Require(Mathf.Abs(sun.magnitude - 1) < 0.001f && Vector3.Distance(sun, expectedSun) < 0.01f,
                    "J2000SunDirectionUnity", sun.ToString("F3"));

            double r = Math.Sqrt(0.5);
            Quaternion reflected = SpatialDynamicsAdapter.Rotation(new[] { r, r, 0, 0 }, 0);
            Vector3 actual = reflected * SpatialDynamicsAdapter.Polar(new[] { 2.0, -3, 4 }, 0);
            Vector3 expected = SpatialDynamicsAdapter.Polar(new[] { 2.0, -4, -3 }, 0);
            Vector3 ax = SpatialDynamicsAdapter.Axial(new[] { 1.0, 0, 0 }, 0);
            Vector3 byCross = Vector3.Cross(Vector3.up, -Vector3.forward);
            Require(Vector3.Distance(actual, expected) < 1e-5f && Vector3.Distance(ax, byCross) < 1e-5f,
                    "DynamicsReflectionRotationAndAxialAxis", actual.ToString("F3"));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static GameObject CreateBlocker(string name, Vector3 position, Vector3 size, string id, string label)
    {
        GameObject blocker = new GameObject(name);
        blocker.transform.position = position;
        BoxCollider collider = blocker.AddComponent<BoxCollider>();
        collider.size = size;
        SpatialOccluderIdentity identity = blocker.AddComponent<SpatialOccluderIdentity>();
        identity.partId = id;
        identity.displayName = label;
        identity.category = "SelfArm";
        return blocker;
    }

    private static void Require(bool condition, string name, string actual)
    {
        if (!condition) throw new InvalidOperationException(name + " expected pass; actual=" + actual);
        Debug.Log("SPATIAL_ALGORITHM_CASE_PASS " + name + " actual=" + actual);
    }
}

