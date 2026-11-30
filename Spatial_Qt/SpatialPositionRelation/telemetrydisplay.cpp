#include "telemetrydisplay.h"

#include <QJsonArray>
#include <QMap>
#include <QRegularExpression>

namespace {
QString blockersText(const QJsonArray &blockers, const QString &chaserCraftId)
{
    QMap<QString, int> counts;
    static const QRegularExpression cadIdentifier("[A-Fa-f0-9]{20,}|MANIFOLD_SOLID_BREP", QRegularExpression::CaseInsensitiveOption);
    for (const auto &value : blockers) {
        const QJsonObject hit = value.toObject();
        const QString owner = hit.value("ownerCraftId").toString();
        QString part = hit.value("partName").toString(hit.value("displayName").toString());
        if (part.isEmpty() || cadIdentifier.match(part).hasMatch()) {
            const QString category = hit.value("category").toString();
            part = category == "SelfArm" ? "机械臂" : category == "SolarArray" ? "太阳翼" : "舱体结构件";
        }
        const QString role = owner.isEmpty() ? "归属未标记的" : owner == chaserCraftId ? "己方航天器的" : "对方航天器的";
        ++counts[role + part];
    }
    QStringList text;
    for (auto it = counts.cbegin(); it != counts.cend(); ++it)
        text.append(QString("%1（%2 件）").arg(it.key()).arg(it.value()));
    return text.isEmpty() ? QString("—") : text.join("、");
}

QString numeric(const QJsonValue &value, double scale = 1, int digits = 1)
{
    if (!value.isDouble()) return "无数据";
    const double scaled = value.toDouble() * scale;
    if (scaled > 0 && digits == 1 && scaled < 0.05) return "<0.1";
    return QString::number(scaled, 'f', digits);
}
}

QStringList TelemetryDisplay::headers()
{
    return {"仿真时刻 (s)", "敏感器 / 通道", "输出 / 预警类型", "实测值", "当前阈值", "方向建议", "数据来源",
        "采样点入场", "当前遮挡", "预计遮挡区间 (s)", "可见点/总点数", "面积入场/可见 (%)",
        "太阳入射 (°)", "直射受光 (%)", "遮挡来源"};
}

QStringList TelemetryDisplay::headerHelp()
{
    return {"多体动力学模块时钟。预测行显示本条件预计首次触发时刻。", "己方航天器的敏感器或通道。",
        "逐项显示当前预警或离屏预测预警。普通遥测行保留主时间轴下的传感器量测。",
        "光心至最近有效命中点的距离、到遮挡投影边缘的最小夹角，或归一化直射受光。",
        "触发本条预警时采用的敏感器阈值。", "Unity 随条件返回的定性调整方向。",
        "区分当前原生帧量测与同一动力学会话离屏预测。",
        "全部、部分、出场分别对应全部、部分、零个采样点落入视锥。",
        "对入场点发出视线，判断是否被结构遮挡。", "记录原生轨迹上的预计几何遮挡时间段。",
        "入场且未被遮挡的点数和全部目标点数。", "第一个值仅判断视场，第二个值扣除遮挡。",
        "镜头入口朝外法线与指向太阳的方向之间的夹角。", "无遮挡且入口正对太阳为 100%。",
        "按实际命中碰撞件及其航天器实例分组。"};
}

// 按 Unity 给的 illuminationReason 字符串生成对应的悬停说明。
// 这里只翻译原因码，不根据角度或遮挡重新推导原因。
QString TelemetryDisplay::illuminationHelp(const QJsonObject &sensor)
{
    const auto reason = sensor.value("illuminationReason").toString();
    if (reason == "earthShadow") return "航天器处于地影";
    if (reason == "behindEntrance") return "太阳在镜头入口背面";
    if (reason == "structureShadow") return "太阳圆盘采样全部被结构遮挡";
    if (reason == "direct") return QString("入射余弦 %1，太阳圆盘可见 %2%")
        .arg(numeric(sensor.value("incidenceCosine"), 1, 4), numeric(sensor.value("sunVisibleFraction"), 100));
    return {};
}

QStringList TelemetryDisplay::warningRow(const QJsonObject &condition, const QString &name, bool predicted)
{
    const QString kind = condition.value("kind").toString();
    const bool light = kind == "illumination";
    const bool distance = kind == "occlusionDistance";
    if (!light && !distance && kind != "occlusionAngle") return {};
    const QString category = light ? "严重光照" : distance ? "遮挡距离" : "遮挡角度";
    const QString unit = light ? "%" : distance ? " m" : "°";
    const double scale = light ? 100 : 1;
    const int digits = distance ? 3 : 2;
    return {numeric(condition.value("timeSec"), 1, 2), name,
        (predicted ? QString("预测 · ") : QString("当前 · ")) + category,
        numeric(condition.value("measured"), scale, digits) + unit,
        (light ? QString("> ") : QString("< ")) + numeric(condition.value("threshold"), scale, digits) + unit,
        condition.value("direction").toString(),
        predicted ? "多体动力学同源离屏预测" : "多体动力学当前帧"};
}

// 把 Unity 给出的单传感器遥测字段格式化成表格的一行中文，不改变计算值。
// visible/total 显示为点数比，面积和归一化光照比例乘 100 显示百分数；夹角保留角度字段原单位。
// 字段不是 JSON 数值时显示“无数据”；预测字段还受 predicting 开关限制。
QStringList TelemetryDisplay::row(const QJsonObject &sensor, const QString &name, const QString &chaserCraftId, bool predicting)
{
    const auto status = sensor.value("status").toString();
    const bool future = predicting && sensor.value("futureOcclusion").toBool();
    QString forecast = "—";
    if (future) {
        forecast = QString("%1–%2 s").arg(numeric(sensor.value("futureOcclusionStartSec")),
                                               numeric(sensor.value("futureOcclusionEndSec")));
    } else if (predicting && sensor.value("trajectoryForecastComplete").toBool()) {
        forecast = "至 80 s 无遮挡";
    } else if (predicting && sensor.value("trajectoryForecastThroughSec").toDouble() > 0) {
        forecast = QString("已预测至 %1 s").arg(numeric(sensor.value("trajectoryForecastThroughSec")));
    }
    const QJsonValue totalValue = sensor.value("totalPointCount");
    const int total = totalValue.toInt();
    const int inFov = sensor.value("inFovCount").toInt();
    const int visible = sensor.value("visibleCount").toInt();
    QString fieldOfView = "无数据";
    QString points = "无数据";
    if (totalValue.isDouble()) {
        fieldOfView = total <= 0 ? "未配置" : inFov == 0 ? "出场" : inFov == total ? "全部入场" : "部分入场";
        points = total <= 0 ? "未配置" : QString("%1/%2（%3%）").arg(visible).arg(total)
            .arg(QString::number(double(visible) / total * 100, 'f', 1));
    }
    QString recommendation = sensor.value("recommendation").toString();
    if (!sensor.value("targetResolved").toBool(true)) recommendation.prepend("按当前目标计算 · ");
    if (inFov > 0 && sensor.value("occlusionAngleAvailable").toBool())
        recommendation += " · 遮挡角 " + numeric(sensor.value("occlusionAngleDeg"), 1, 2) + "°";
    const bool lightAvailable = sensor.value("illuminationAvailable").toBool(true);
    return {QString(), name, "当前遥测", QString(), QString(), recommendation, "多体动力学当前帧",
        fieldOfView, status == "FullyBlocked" ? "完全遮挡" : status == "PartiallyBlocked" ? "部分遮挡" : "—",
        forecast,
        points, numeric(sensor.value("targetAreaInFovRatio"), 100, 0) + " / " + numeric(sensor.value("visibleTargetAreaRatio"), 100, 0),
        lightAvailable ? numeric(sensor.value("sunIncidenceDeg")) : "无数据",
        lightAvailable ? numeric(sensor.value("normalizedIllumination"), 100) : "无数据",
        blockersText(sensor.value("blockers").toArray(), chaserCraftId)};
}
