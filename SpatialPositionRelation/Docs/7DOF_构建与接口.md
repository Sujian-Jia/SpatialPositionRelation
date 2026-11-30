# 7DOF 方案 A · 构建、接口与模型标定

2026-11-27。主体和符号约定以 [7DOF 集成门禁](7DOF_集成门禁.md) 的方案 A 为准。`station` 是己方，拥有七关节机械臂及六路敏感器。`visitor` 是目标，负责初段主动接近。SPR/1 `chaser` 仍指己方，ID 为 `SpaceStation`。目标 ID 为 `CrewVehicle`。两器实例均使用 `Assets/Prefabs/服务航天器.prefab`。

## 构建与运行

从项目根目录执行 Windows PowerShell 命令。当前环境使用 Qt 6.12.0 MinGW x64、MinGW 13.1、Unity 2022.3.62f3、Git 和 Python 3。构建以 `multibody_dynamics_7DOF` 当前源码为原生模型和验证基准，独立编译原始 CLI 后生成本次对照 CSV。

```powershell
powershell -ExecutionPolicy Bypass -File Spatial_Qt/build.ps1
```

构建先运行 native Release 两组自检、`arm` 和 `station` 全程基线比对，再运行 Unity 算法自检、构建 Win64 Player、构建 Qt Release 并部署。`-DistributionDirectory` 可以输出到独立验证目录。Qt、Unity 和 native 构建日志在 `Spatial_Qt/SpatialPositionRelation/build/logs`。原生 CSV、事件时钟对比与 DLL 位于 `Spatial_Qt/SpatialPositionRelation/build/native7dof-axis`。

双击 `dist/SpatialPositionRelation.exe`。点「播放」推进 arm 工况，「暂停」冻结当前步骤，「复位」返回原生初态。「倍率」控制逐步推进的速度，轨道页倍率控制太阳与地影显示。固有的仿真步长为 0.001 s，原生样本间隔为 0.02 s。Unity 主线程按时间累加，保留未执行的子步时间，设备吞吐不足时实际播放时间可能长于倍率换算。点「运行状态」→「查看中文运行记录」查看用户日志。窗口、相机、帆板与记录的操作见发布包使用说明。

```powershell
$payload='Spatial_Qt/SpatialPositionRelation/build/release-payload/<构建号>'
$baseline='Spatial_Qt/SpatialPositionRelation/build/native7dof-axis/arm-original.csv'
py -3 -X utf8 SpatialPositionRelation/Native7Dof/player-regression.py "$payload/Unity/SpatialUnity.exe" "$payload/config/default_config.json" $baseline 'Spatial_Qt/SpatialPositionRelation/build/player-regression' --audit-sensors --check-frustum --check-warning-thresholds
```

## SPR/1 与 P/Invoke

- 保留 UTF-8 JSONL 和原有 `state`、`telemetry` 类型。`demoDocking` 控制播放，`demoRunId` 变化时重建会话，`dynamicsSpeed` 取 0.25 至 16。旧关节、距离、姿态和轨迹输入可出现在报文中，动力学状态由本机原生会话输出。
- `telemetry.dynamics` 带 `timeSec`、`mode`、`jointAnglesRad`、`eventTimesSec`、两器质心/端口位姿、速度、工具位姿及应用后的参考系。距离字段为 `portDistanceM`、`centerDistanceM`、`axialGapM`、`toolDistanceM`。`telemetry.jointsDeg` 保留度制，`relativePositionUnity` 为己方质心减目标质心的 Unity 世界米制向量。预报字段保留，本工况的 `trajectoryForecastAvailable=false`。
- ABI 在 `Native7Dof/Spr7Api.h`。`Spr7_Create` 固定选择 `ArmCapture` 和 `RigidComposite`。`Spr7_Advance` 限制在 20 步采样边界，`Spr7_Read` 只在采样边界读取，`Spr7_Destroy` 释放。`Spr7Frame` 以 168 个连续 double 传输。锁紧设置时刻为 58.000 s。首次发出的原生控制器锁紧命令在 58.001 s，原状态机接受并切到锁紧在 58.002 s。
- 原 CLI 按样本边界截断浮点时钟。DLL 使用相同的 1 ms 逻辑节拍及 20 ms 边界规则，保留极少数输出边界的浮点舍入补步。控制器与接触判定因此读到与独立 CLI 完全一致的时间。

## 模型与适配边界

| 项目 | v7 接入 |
| --- | --- |
| 世界 / 本体换基 | `SpatialDynamicsAdapter` 以 `P = diag(1,1,−1)` 变换位置和线速度，以 `det(P)P` 变换轴向向量和四元数向量部。两器根节点直接接收原生质心和本体姿态。 |
| 七关节 | `GeometryAt` 提供每个关节的空间通过点和方向。Adapter 按 J1 至 J7 写入原始层级里的运动节点，保留自身父子关系、固定安装基准和模型尺度。刚性网格本身保持导入形状，原生柔性位移随下游关节点应用。 |
| 端口 | 使用 1126 装配端面，站侧 −X、来访器 +X。端面与 C++ 输出各自有观测节点。舱体三路光学安装以该端面为基准。 |
| 工具与捕获目标 | J7 子节点「关节7坐标（1）」提供工具实拍基准。与 J7 共点，按原有局部 X 半转核对方向。来访器捕获参考取原始「机械臂到达点的坐标」。 |
| 换模 | 在 `SpatialSceneBuilder.CreateCraft` 指定已有航天器 Prefab。提交端面、安装基座、七轴通过点与正向、工具/捕获点、太阳翼及敏感器安装坐标，更新模块配置并逐帧复核。 |

## 原工程与构建副本

`multibody_dynamics_7DOF` 全目录只读。`Native7Dof/original.patch` 仅应用于暂存副本。`main.cpp` 的默认工况提取为 CLI 和原生会话共用函数，CLI 入口照常。构建副本的 `DockingDynamics.hpp` / `.cpp` 加入只读的 `ArmJointFrames`，从已有 `GeometryAt` 读取七关节。原生控制器、Kane 方程、RK4、接触和分离源码保持原样。

## 历史构建记录

构建 `20261127_011953_663`。Qt、Unity Win64、26 项算法自检、原生 CLI 的两组自检均通过。原生 DLL 的 4,001 帧 arm 输出与归档 CSV 模式逐帧一致。`q` 最大差为 6.83×10⁻¹²。原生锁紧工况的端口发布位置和速度差为 0，两质心最大速度差为 9.065 mm/s。独立 Windows Player 两次跑满 80 s，末态一致。Player 内实测夹爪参考与原生位姿最大位置偏差 8.377 μm，七关节最大 4.285 μm。夹爪及关节四元数最小同符号分量距离均小于 8.0×10⁻⁷。锁紧时实际端面最大间距 0.239 μm。几何误差为这套组内显示模型的 Transform 对比结果。

正式发布中保留可直接运行的 Qt exe、完整 Unity 子目录及本机运行库。已对 192 个文件逐一比较候选包与发布目录的 SHA-256。当前机旧发布版本为 `20261124_115912_584`，归档于 `归档/旧发布/dist-20261124_115912_584-before-7DOF/`。正式入口用旧用户 JSON 的隔离副本复验。验收档案含候选包数值回归、正式包截图和只读参考目录核查。

[验收矩阵及复验步骤](ACCEPTANCE_MATRIX.md) · [日志、报文和截图](../../归档/验收证据/20261127_7DOF集成/验收证据.md)
[本次交付逐文件清单](7DOF_文件清单.md)。
