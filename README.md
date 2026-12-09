# 空间位置关系计算模块

用于验证在轨交会对接工况中的相对位姿、敏感器视场、遮挡与光照算法。应用在 Windows 上用 Qt 提供操作界面，在右侧嵌入 Unity 三维视图。默认 `arm` 工况持续 80 秒，覆盖来访器接近、机械臂抓捕和搬运、端口接触、锁紧及分离。

![Windows 发布版的实际运行界面，包含 Qt 操作面板、Unity 三维总览、两路相机画面和敏感器遥测表](Spatial_Qt/docs/runtime-screenshot.jpg)

*默认 `arm` 工况在 51.48 秒时的对接画面。*

## 功能演示

下面四段循环画面取自程序实际录制的 `CRDS-PORT` 敏感器相机帧与逐帧遥测，分别演示相对位姿与视场进出、遮挡判据、太阳光照，以及界面各区域的放大与倍速操作。

<table>
  <tr>
    <td align="center" width="50%"><img src="assets/media/approach/demo.gif" width="430" alt="目标进入并退出敏感器视场的接近过程"></td>
    <td align="center" width="50%"><img src="assets/media/occlusion/demo.gif" width="430" alt="中央区域放大后的可见比例与遮挡物变化"></td>
  </tr>
  <tr>
    <td align="center"><strong>接近过程 · 目标进出视场</strong></td>
    <td align="center"><strong>遮挡判据 · 可见比例与遮挡物</strong></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="assets/media/illumination/demo.gif" width="430" alt="太阳入射角、可见采样点与遮挡比随时间变化"></td>
    <td align="center" width="50%"><img src="assets/media/interface/demo.gif" width="430" alt="Qt 面板、Unity 总览、双路相机与遥测表的局部放大导览"></td>
  </tr>
  <tr>
    <td align="center"><strong>太阳光照 · 遮挡与受光</strong></td>
    <td align="center"><strong>界面导览 · 局部放大与倍速</strong></td>
  </tr>
</table>

相机帧与状态、可见比例、遮挡比取自同一帧遥测。播放、倍率、视角和各列遥测的含义见下一节。

## 运行与操作

从 [GitHub Releases](https://github.com/Sujian-Jia/SpatialPositionRelation/releases/latest) 下载 `SpatialPositionRelation.exe` 后双击。使用本地构建时，双击 `dist/SpatialPositionRelation.exe`。右上角显示「Unity 就绪 · TCP 已连接」后可开始操作。发布包内含 Qt、Unity Player、原生动力学插件和默认参数。首次运行会将依赖解包到 `dist/.spatial-runtime/`。当发布目录位于 C 盘或无法建立缓存时，程序会查找可写的非 C 盘本地固定卷。

- 在「位置/机构」点击「播放」。可以暂停、继续、调整播放倍率和复位。演示中的七关节角取自同一帧原生状态。空闲时可用「测试关节角」查看本地装配响应，开始演示后回到原生角回显。
- 在 Unity 总览内可同时勾选多路相机，双击子画面放大或还原。可切换固定和可拖动视角，也可在 Qt 开关视场锥和太阳矢量。太阳翼默认自动对日，可切到手动检查转轴。
- 「轨道/姿态」显示两器的仿真惯性姿态。待播放或播放完成时，勾选「测试惯性姿态」可用六个滑块分别在总览中预览己方和目标的 X、Y、Z 欧拉角。角度使用 Unity 世界坐标和 Z → X → Y 旋转顺序。取消勾选、播放、重播或复位会恢复仿真姿态回显。
- 下方表格每个敏感器占一行，依次显示敏感器、受光照角度、可见区域、遮挡情况、遮挡物、预计遮挡区间和方向建议。遮挡情况按目标观测点判断，可见区域按目标投影面积计算。视场内观测点完全遮挡或遮挡比例超过 80% 时，「遮挡情况」显示红字。悬停可查看观测点比例、预警触发值、阈值及预计触发时间。
- 在「敏感器」页可逐路配置视场、预警阈值，保存参数、遥测和相机画面。「运行状态」可打开当前数据目录和中文日志。新安装默认将用户数据写入 `dist/.spatial-runtime/data/`。升级时可继续使用先前的数据目录。

## 工程与计算链路

| 本地目录 | 内容 |
| --- | --- |
| `Spatial_Qt/` | Qt Widgets 工程、默认配置、Windows 启动器与打包脚本 |
| `SpatialPositionRelation/` | Unity 工程、场景与参考模型、原生接口适配和回归脚本 |
| `multibody_dynamics_7DOF/` | 本地交付的 C++ 动力学源码、Eigen 依赖及原生验证材料 |
| `dist/` | Windows 程序及运行缓存 |

```mermaid
flowchart LR
    Qt[Qt 界面] <-->|本机 TCP · SPR/1 JSONL| Unity[Unity Player]
    Unity -->|P/Invoke| Native[原生 7DOF 会话]
    Native -->|复制会话| Forecast[离屏预测]
    Forecast -->|同一遮挡与光照判据| Unity
```

原生模块按 1 ms 定步长推进，每 20 ms 取样。Unity 的 `SpatialDynamicsAdapter` 负责坐标映射并将原生位姿用于显示和空间关系计算。预计遮挡由独立的原生会话副本推进至工况终点，主仿真由实时会话推进。

入场测试与显示使用同一组半视场角。水平和垂直视场角相等时使用圆锥，其余使用椭圆锥。遮挡距离取有效射线的最近命中距离。遮挡角按目标视线到有效遮挡部件投影边缘的最小夹角计算，已遮挡记为 0°，目标观测点均出视场时跳过角度判定。预警启用后，距离和角度分别在小于各自阈值时触发，强光在直射受光值大于阈值时触发。阈值和机位参数可按敏感器调整。

## 从源码构建

构建环境为 Windows x64、Unity `2022.3.62f3`、Qt `6.12.0` MinGW x64、MinGW-w64 GCC `13.1`、CMake `3.16+`、PowerShell 7、Git、Git LFS 和 Python 3。工具路径集中在 `Spatial_Qt/build.ps1` 和 `SpatialPositionRelation/Native7Dof/build-native.ps1`，默认指向本机 `D:\Software` 下的安装。环境不同可调整这两个脚本的路径。

GitHub 仓库分发 Qt、Unity 及适配层源码。克隆后拉取 Git LFS 模型，并将交付的 `multibody_dynamics_7DOF` 放到仓库根目录，保留其中的 `CMakeLists.txt` 和 `Eigen/`。Windows EXE 随 GitHub Releases 分发，运行数据保存在本机。

```powershell
git lfs pull
pwsh -NoProfile -ExecutionPolicy Bypass -File .\Spatial_Qt\build.ps1
```

构建依次执行原生自检与 `arm`、`station` 曲线基线比对、Unity 算法自检和 Win64 Player 构建、Qt Release 编译及封装。默认输出 `dist/SpatialPositionRelation.exe`，也可用 `-DistributionDirectory` 指定位置。构建日志保存在 `Spatial_Qt/SpatialPositionRelation/build/logs/`。

## 使用说明

相机操作、数据保存和运行日志说明见 [Windows 使用指南](Spatial_Qt/SpatialPositionRelation/config/发布使用说明.md)。
