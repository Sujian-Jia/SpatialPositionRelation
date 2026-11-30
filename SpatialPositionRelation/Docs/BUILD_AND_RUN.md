# 构建与运行

## 运行 Windows 发布版

双击 `dist` 下的 [SpatialPositionRelation.exe](../../dist/SpatialPositionRelation.exe)。等待右上角显示「Unity 就绪 · TCP 已连接」。在「位置/机构」点击「播放」可运行 80 秒工况。

构建 `20261130_171909_292`，`dist` 仅交付一个 EXE。程序内含 Qt、Unity、原生插件和默认 JSON，首次打开自动释放到发布目录外的非 C 盘缓存。本机缓存和用户数据分别在 `.spatial-runtime` 与 `.spatial-runtime/data`。右上角「运行状态」可查看实际数据目录和中文运行记录。 [交付清单](../../归档/验收证据/第七轮/切换新模块/正式版/dist-交付清单.json) · [无参数启动画面](../../归档/验收证据/第七轮/切换新模块/正式版/正式版-无参数启动.jpg) · [解包文件核验](../../归档/验收证据/第七轮/切换新模块/正式版/正式解包哈希复核.json)

复验预警时，从初态进入「敏感器」，选择「对接电视相机 B」，把遮挡角阈值设为 1.00° 并启用预警。按 Enter 或离开输入框后生效。出厂安装参数的 0.00 s 可看到底表出红色「0.28° < 1.00°」预警。当前与未来条件都在同一张表，按触发时刻排序。 [实际预警画面](../../归档/验收证据/第七轮/切换新模块/发布候选/Qt-角度预警.jpg) · [两次运行的三类预警报文](../../归档/验收证据/第七轮/切换新模块/正式版/player-verified/warning-examples.json)

## 从源码构建

需要 Qt 6.12.0 MinGW x64、Unity 2022.3.62f3、CMake、Git、Python 3、原生计算交付及已导入的参考模型。在项目根目录运行下列命令。脚本编译原生 DLL 并比对基线，运行 Unity 算法自检并生成 Win64 Player，构建 Qt Release，再封装单个 EXE。发布目录应为空或仅有上次构建的 EXE。更新发布前关闭运行中的版本。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File Spatial_Qt\build.ps1
```

另建候选文件时可使用 `-DistributionDirectory`。构建日志及载荷清单位于 `Spatial_Qt/SpatialPositionRelation/build/logs`。用于源码回归的暂存载荷位于 `Spatial_Qt/SpatialPositionRelation/build/release-payload/<构建号>`。 [正式构建记录](../../归档/验收证据/第七轮/切换新模块/正式版/build-summary-20261130_171909_292.log)

```powershell
$payload='Spatial_Qt/SpatialPositionRelation/build/release-payload/<构建号>'
$csv='Spatial_Qt/SpatialPositionRelation/build/native7dof-axis/arm-original.csv'
py -3 -X utf8 SpatialPositionRelation/Native7Dof/player-regression.py "$payload/Unity/SpatialUnity.exe" "$payload/config/default_config.json" $csv 'Spatial_Qt/SpatialPositionRelation/build/player-regression' --audit-sensors --check-frustum --check-warning-thresholds
```

## 历史版本记录

第四轮定版验证用 `20261127_220036_022`，当时位于 `release` 验证包。带此前用户配置启动时，默认腕部和肘部机位会在加载时迁移。[实机终态](../../归档/验收证据/第四轮_方案A位姿/最终版-80秒完成.jpg) · [构建记录](../../归档/验收证据/第四轮_方案A位姿/build-final.log)


第四轮较早的 `dist` 入口版本曾为 `20261127_163137_130`。分发时保留整个 `dist`，其中包含 Qt 运行库、Unity Player 和原生 DLL。该版记录留在 [旧发布资料](D:/Project/261121SpatialPositionRelation/归档/旧发布/dist-20261127_144403_227-before-cone)。如需复现该版本，从对应源码重新构建到归档外的目录。旧用户数据位于原数据目录。

在「位置/机构」点「播放」，观察机械臂与目标捕获座。预测进度和首个遮挡区间在「未来预警」列。点「暂停」可冻结工况和预测，点「复位」可清空旧预测。勾选「显示射线」可看透明圆锥面或椭圆锥面。点击 Unity 总览内的「可拖动视角」，再用鼠标左键环绕和滚轮缩放。

点主窗口右上角「运行状态」→「查看中文运行记录」查阅事件。需要原始 TCP 报文时可从同一窗口打开「诊断文件」。

## 第四轮候选

第四轮曾以 `candidate` 验证以下界面行为。运行位置/机构页时，待播放或结束状态可勾选「测试关节角」。播放和暂停时七轴由遥测回显。「显示太阳矢量方向」切换既有日盘、箭头和标签。

在 `D:\Project\261121SpatialPositionRelation` 运行以下命令可另建候选目录，并运行真实 Windows Player 回归。`dist/Unity/SpatialUnity.exe` 若为第三轮正式版，用同样的脚本加末尾参数 `--no-presentation` 做旧版对照。脚本严格核对动力学和几何量，记录冻结帧的六路 PNG 摘要和遮挡部件差异。`--strict-pictures` 将任何 PNG 字节差异计为失败，`--strict-blockers` 将部件名单差异计为失败。候选版和无预览对照均实测到少量像素变化及部件名单差异，详见验收记录。

```powershell
py -3 -X utf8 SpatialPositionRelation/Native7Dof/player-regression.py dist-candidate/Unity/SpatialUnity.exe dist-candidate/config/default_config.json '归档/验收证据/20261127_算法核对与锥面/original-arm-replay.csv' Spatial_Qt/SpatialPositionRelation/build/native7dof/player-regression
```

分发和复验见 [验收矩阵](ACCEPTANCE_MATRIX.md) · [界面回归](第四轮界面交互与回归.md) · [模型标定与替换](7DOF_装配标定.md) · [TCP 字段](TCP_PROTOCOL.md)。
