# SPR/1 装配与预测增量

TCP 仍使用 UTF-8 JSONL。`state` 的 `demoDocking`、`demoRunId` 和 `dynamicsSpeed` 分别控制播放、复位与倍速。原生会话唯一提供动力学状态。

| 遥测字段 | 含义 |
| --- | --- |
| `dynamics.appliedGripper` / `dynamics.appliedGrapple` | 组内夹爪 `basePlate` 和目标 `轴顶点` 在 Unity 世界系的位置，单位 m。 |
| `dynamics.basePivot`, `baseFoot`, `baseSeat`, `grappleFoot`, `grappleSeat` | 实际装配基准点。`linkStarts`、`linkEnds` 按七段索引给出依据 FBX 顶点拟合并父接到实际网格上的近端、远端接合基准。 |
| `sensors[].trajectoryForecastAvailable`, `trajectoryForecastComplete` | 当前之后已有结果、预测已算到 80 s。 |
| `trajectoryForecastThroughSec`, `trajectoryForecastWindowSec`, `trajectoryForecastSampleSec` | 预测已算到的工况时刻、当前时刻至 80 s 的预测窗、0.02 s 采样间隔。 |
| `futureOcclusion`, `futureOcclusionStartSec`, `futureOcclusionEndSec` | 当前及未来已算区间的首个连续遮挡段。部分和全部遮挡均计入。预测未完成时，开放区间的末端随计算进度更新。 |
| `trajectoryForecastBlockedSec`, `trajectoryForecastOutOfFovSec`, `trajectoryForecastPeakBlockedRatio` | 已算部分中，从当前时刻计的累计遮挡时间、累计出场时间及峰值遮挡点占入场点比例。 |

Qt 的实时遥测约每 0.2 s 刷新。预测 C++ 步长 0.001 s，隔离场景遮挡按每 0.02 s 原生样本计算。连接和报文实例如附 [验收记录](D:/Project/261121SpatialPositionRelation/归档/验收证据/20261127_装配与预测/最终版-原始SPR1报文选段.jsonl)。

## 第四轮显示命令

Qt 可在 SPR/1 握手后发送 `presentation`。Unity 按 `demoRunId` 门控并通过现有遥测持续输出动力学及传感器数据。该显示命令适用于总览日盘、箭头和预览网格。同一轮中播放和暂停锁定预览。未开始或原生已完成且未继续推进时，可带七项角度。空数组退出预览。`state`、`telemetry` 与 C++ ABI 的动力学语义沿用原定义。

```json
{"protocol":"SPR/1","type":"presentation","demoRunId":1,"showSunVector":true,"previewJointDegrees":[35,-15,20,50,45,-80,100]}
```

这是实际回归发出的命令。用户设定不勾选测试时，Qt 发送时省略 `previewJointDegrees`。省略与空数组均清空预览。光照计算继续使用原场景太阳向量，`showRays` 留在 `state` 消息。真实出入站包见 [Player TCP](../../归档/验收证据/第四轮_测试关节与任务书/windows-player-candidate/tcp.jsonl)。

方案 A 的机械臂三路通过既有 `targetId` 传 `GRAPPLE-FIXTURE`，`sampleRadiusM` 表示示意采样的半跨距，默认 0.015 m。靶标解析、遮挡和预测引用同一捕获座基准。见 [实机字段值](../../归档/验收证据/第四轮_方案A位姿/qt-final/qt-state-migrated.json)。

## 第五轮 · 固定机位与同帧核对

原 `state.sensors[]` 继续传安装基准、局部欧拉角、水平和垂直全 FOV。使用 `modelSurface` 时，三台站侧机位继承已注册的本体装配变换。Qt 和 Unity 继续用同一份 JSON 配置及 `SPR/1`。已有受光告警仍使用单路 `warningEnabled` 和 `warningThreshold`。距离、角度口径待确认，协议目前没有对应值。

验收时以 `-spatialAuditSensors` 启动 Unity Player。`type=sensorFrame` 含 `opticalCoverage`，其中 `nativeTimeSec` 与暂停遥测使用同一原生时标，`centerM` 和 `axis` 在 Unity 世界系，半角单位为度，剪裁距离为米。`firstHits[]` 记录 441 条抽样射线的首命中身份和归属，`noHit` 和 `unidentified` 给出余数。该命令只用于取证。在 Player 日志中 `SPATIAL_BATCH_AUDIT` 逐帧记录候选数、回查数、串并行耗时和一致性。真实报文见 [截图样本](../../归档/验收证据/第五轮/cameras-cone-audit/keyframes.json)。

`-spatialAuditStopSteps` 与 `-spatialAuditSensors` 同时使用。每个逗号分隔的值是一个 20 ms 样本的原生积分步号，按从 1 开始的 `demoRunId` 匹配。例如 `43600,58000,58020,64000,64020` 对应五个取证回放。未设置停点的运行号沿用常规播放。取证使用现有 `state` 和 `captureSensor` 报文。

普通 `telemetry` 在同一个 `stateSeq` 下返回 `sensors[].opticalCenter`、`frustumVisible`、`frustumVertex` 和 `frustumOriginErrorM`。`frustumVisible=true` 表示本周期启用了该路锥面网格。此时 `frustumVertex` 是已绘制网格的世界坐标顶点，`frustumOriginErrorM` 是该点至光心的欧氏距离，均按米读取。关闭锥面或选择其他路时，`frustumVisible=false`，顶点及误差的缺省值应忽略。`state.showRays` 控制总开关，`state.raySensorId` 为空时显示全部启用机位。

[Qt 原始配置与同帧遥测](../../归档/验收证据/第五轮/qt-193553-cone/视锥TCP同帧核对.json) · [Player 筛选回归](../../归档/验收证据/第五轮/release-193553-player/frustum-checks.json)

## M06a 阈值与指定条件的回报

- `state.sensors[]` 新增 `occlusionDistanceThresholdM` 与 `occlusionAngleThresholdDeg`。旧配置无这两个字段时读作 0。`warningThreshold` 仍为归一化受光门限，Qt 按百分比编辑。`warningEnabled` 控制本敏感器的预警输出。
- `telemetry.sensors[]` 新增 `occlusionDistanceAvailable`、`occlusionDistanceM`、`warningConditions[]`、`forecastWarningConditions[]`。只有可用位为真时有测距值。数组元素字段为 `kind`、`measured`、`threshold`、`timeSec`、`direction`。`kind=occlusionDistance` 的值用米，`kind=illumination` 的值用 0 至 1 的受光比例。双条件同时满足时两条均输出。
- `warning` 表示当前数组是否有触发项。离屏预测数组每类回报尚未过去的第一次触发时间，`timeSec` 使用原生仿真秒。纯几何 `futureOcclusion*` 保留此前语义，受光独立计算。角度字段与触发条件见下节。


## M06a 遮挡角启用

`telemetry.sensors[]` 新增 `occlusionAngleAvailable`（布尔值）和 `occlusionAngleDeg`（度）。可用位为假时忽略角度值。Unity 在入场合作点的各条目标视线中，取光心到有效遮挡部件投影边缘的最小夹角。任一入场视线已被有效部件挡住时回报 0°。目标全部出场或无有效遮挡轮廓时，可用位为假。实时与同源离屏预测采用同一几何查询。

`warningConditions[]` 和 `forecastWarningConditions[]` 支持 `kind=occlusionAngle`。`measured` 和 `threshold` 均为度。每类条件独立输出。未来数组每类回报当前仿真时刻起的首次触发，时间按原生秒。实测角度严格小于 `occlusionAngleThresholdDeg` 时触发。`occlusionAngleThresholdDeg=0` 关闭角度告警。 [Qt 同序号配置和完整预测](../../归档/验收证据/第六轮/M06a遮挡角/Qt-同序号配置与80秒预测.json) · [实际条件报文](../../归档/验收证据/第六轮/M06a遮挡角/Player/warning-examples.json)


## v7 新模块工况与 Qt 下方预警表

SPR/1 的报文类型和字段保留。`dynamics.timeSec` 仍为 20 ms 样本时钟，`eventTimesSec` 为原生事件时刻。0.00 s 的对接口间隙为 0.450 m，显示中的端口、机体和七轴对应 `multibody_dynamics_7DOF` 的 80 s 原生运行。`applied*` 是已应用的 Unity 节点测量。`linkStarts` / `linkEnds` 为原装配网格端部测点，两端测点距离可包含网格重叠和形状差异。

Qt 下方表格汇总 `warningConditions` 与 `forecastWarningConditions`。每条保留仿真时间、敏感器、触发值、阈值、方向建议和来源。当前条件来自同一时刻的遥测，未来条件来自 C++ 会话的离屏分叉。已有遮挡时角度记为 0°，目标全部出场时该角度不可用。阈值使用严格小于距离/角度和严格大于严重光照等级。暂停冻结预测，复位清旧表。
