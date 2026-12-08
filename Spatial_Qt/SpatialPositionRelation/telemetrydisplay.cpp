#include "telemetrydisplay.h"

#include <QJsonArray>
#include <QMap>
#include <QRegularExpression>

namespace {
constexpr int SevereOcclusionPercent = 80;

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

QString illuminationReason(const QJsonObject &sensor)
{
    const auto reason = sensor.value("illuminationReason").toString();
    if (reason == "earthShadow") return "航天器处于地影";
    if (reason == "behindEntrance") return "太阳在镜头入口背面";
    if (reason == "structureShadow") return "太阳被结构遮挡";
    return {};
}

QString warningValue(const QJsonValue &value, double scale, const QString &unit, int digits = 6)
{
    if (!value.isDouble()) return "无数据";
    return QString::number(value.toDouble() * scale, 'g', digits) + unit;
}

struct Alerts {
    QStringList current;
    QStringList forecast;
    QStringList details;

    QString summary() const
    {
        if (!current.isEmpty() && !forecast.isEmpty()) return "当前及预计预警";
        if (!current.isEmpty()) return "当前预警 · " + current.join("、");
        if (!forecast.isEmpty()) return "预计预警 · " + forecast.join("、");
        return {};
    }
};

void appendUnique(QStringList &list, const QString &value)
{
    if (!value.isEmpty() && !list.contains(value)) list.append(value);
}
}

QStringList TelemetryDisplay::headers()
{
    return {"敏感器", "受光照角度", "视场范围内的可见区域", "遮挡情况", "视场中的遮挡物", "预计遮挡区间", "方向建议"};
}

QStringList TelemetryDisplay::headerHelp()
{
    return {"当前工况中的敏感器。", "镜头朝向与太阳方向的夹角。强光预警和直射受光详情也在此查看。",
        "目标总面积中落入视场且未被遮挡的比例。悬停可查看遮挡前的入场面积比例。",
        "按目标观测点判断当前遮挡情况。距离及角度预警的详情可悬停查看。",
        "挡住目标观测点或目标可见面积的部件。", "沿当前轨迹预计发生几何遮挡的时间区间。",
        "优先显示当前预警的调整建议。悬停可查看完整建议。"};
}

TelemetryDisplay::Row TelemetryDisplay::row(const QJsonObject &sensor, const QString &name,
    const QString &chaserCraftId, bool predicting)
{
    Alerts lightAlerts, occlusionAlerts;
    QStringList directions;
    const auto collectAlerts = [&](const QJsonArray &conditions, bool predicted) {
        for (const auto &entry : conditions) {
            const auto condition = entry.toObject();
            const QString kind = condition.value("kind").toString();
            const bool light = kind == "illumination";
            const bool distance = kind == "occlusionDistance";
            if (!light && !distance && kind != "occlusionAngle") continue;

            auto &alerts = light ? lightAlerts : occlusionAlerts;
            const QString label = light ? "强光" : distance ? "距离" : "角度";
            appendUnique(predicted ? alerts.forecast : alerts.current, label);
            const QString phase = predicted ? "预计预警" : "当前预警";
            const QString category = light ? "强光干扰" : "遮挡" + label;
            const QString unit = light ? "%" : distance ? " m" : "°";
            const double scale = light ? 100 : 1;
            const QString trigger = predicted && condition.value("timeSec").isDouble()
                ? QString("（预计 %1 s 触发）").arg(numeric(condition.value("timeSec"), 1, 2)) : QString();
            const QString direction = condition.value("direction").toString();
            const auto measured = condition.value("measured");
            const auto threshold = condition.value("threshold");
            QString displayValue = warningValue(measured, scale, unit);
            QString displayThreshold = warningValue(threshold, scale, unit);
            if (displayValue == displayThreshold && measured != threshold) {
                displayValue = warningValue(measured, scale, unit, 12);
                displayThreshold = warningValue(threshold, scale, unit, 12);
            }
            QString detail = QString("%1 · %2%3\n%4 %5，阈值 %6").arg(phase, category, trigger,
                predicted ? "预计值" : "当前值", displayValue, displayThreshold);
            if (!direction.isEmpty()) detail += "\n建议：" + direction;
            alerts.details.append(detail);
            appendUnique(directions, direction);
        }
    };
    collectAlerts(sensor.value("warningConditions").toArray(), false);
    if (sensor.value("trajectoryForecastAvailable").toBool())
        collectAlerts(sensor.value("forecastWarningConditions").toArray(), true);

    Row cells;
    cells[Sensor].text = name;
    const bool lightAvailable = sensor.value("illuminationAvailable").toBool(true);
    const auto angle = sensor.value("sunIncidenceDeg");
    auto &sun = cells[SunIncidence];
    sun.text = lightAvailable && angle.isDouble() ? numeric(angle) + "°" : "无数据";
    const auto lightFraction = sensor.value("normalizedIllumination");
    QStringList lightHelp{"受光照角度：" + sun.text};
    if (lightAvailable && lightFraction.isDouble()) lightHelp.append("直射受光：" + numeric(lightFraction, 100) + "%");
    const QString reason = illuminationReason(sensor);
    if (!reason.isEmpty()) lightHelp.append(reason);
    lightHelp.append(lightAlerts.details);
    sun.help = lightHelp.join("\n\n");
    sun.warning = !lightAlerts.details.isEmpty();
    if (sun.warning) {
        const QString summary = !lightAlerts.current.isEmpty() && !lightAlerts.forecast.isEmpty()
            ? QString("当前及预计强光") : !lightAlerts.current.isEmpty() ? QString("当前强光预警") : QString("预计强光预警");
        sun.text += "\n" + summary;
    }

    const auto percent = [](const QJsonValue &ratio) { return ratio.isDouble() ? numeric(ratio, 100) + "%" : QString("无数据"); };
    auto &area = cells[VisibleArea];
    area.text = percent(sensor.value("visibleTargetAreaRatio"));
    area.help = "当前可见：" + area.text + "\n遮挡前落入视场：" + percent(sensor.value("targetAreaInFovRatio"));

    const auto status = sensor.value("status").toString();
    auto &occlusion = cells[Occlusion];
    occlusion.text = status == "FullyBlocked" ? "观测点全部遮挡" : status == "PartiallyBlocked" ? "观测点部分遮挡"
        : status == "Visible" ? "观测点无遮挡" : status == "OutOfFov" ? "观测点在视场外" : "无数据";
    QStringList occlusionHelp{occlusion.text, "遮挡情况按目标观测点判断。可见区域按目标投影面积计算。"};
    const int inFov = sensor.value("inFovCount").toInt();
    const int visible = sensor.value("visibleCount").toInt(-1);
    bool severe = false;
    if ((status == "FullyBlocked" || status == "PartiallyBlocked") && inFov > 0 && visible >= 0 && visible <= inFov) {
        const int blocked = inFov - visible;
        severe = 100LL * blocked > SevereOcclusionPercent * static_cast<qint64>(inFov);
        occlusionHelp.append(QString("视场内观测点遮挡：%1 / %2（%3%）。超过 %4% 时标红。")
            .arg(blocked).arg(inFov).arg(100.0 * blocked / inFov, 0, 'f', 1).arg(SevereOcclusionPercent));
    }
    if (sensor.value("occlusionAngleAvailable").toBool() && inFov > 0)
        occlusionHelp.append("遮挡角：" + numeric(sensor.value("occlusionAngleDeg"), 1, 2) + "°");
    occlusionHelp.append(occlusionAlerts.details);
    occlusion.help = occlusionHelp.join("\n\n");
    const bool hasOcclusionAlert = !occlusionAlerts.details.isEmpty();
    occlusion.warning = status == "FullyBlocked" || severe || hasOcclusionAlert;
    if (hasOcclusionAlert) occlusion.text += "\n" + occlusionAlerts.summary();

    cells[Blockers].text = blockersText(sensor.value("blockers").toArray(), chaserCraftId);
    auto &forecast = cells[ForecastInterval];
    forecast.text = "—";
    const auto through = sensor.value("trajectoryForecastThroughSec");
    if (predicting && sensor.value("futureOcclusion").toBool()) {
        forecast.text = QString("%1–%2 s").arg(numeric(sensor.value("futureOcclusionStartSec"), 1, 2),
            numeric(sensor.value("futureOcclusionEndSec"), 1, 2));
    } else if (predicting && through.toDouble() > 0) {
        forecast.text = sensor.value("trajectoryForecastComplete").toBool()
            ? QString("至 %1 s 无遮挡").arg(numeric(through)) : QString("已预测至 %1 s").arg(numeric(through));
    }

    QString recommendation;
    if (occlusionAlerts.details.isEmpty() && lightAlerts.details.isEmpty()) {
        recommendation = sensor.value("recommendation").toString();
        if (!sensor.value("targetResolved").toBool(true)) recommendation.prepend("按当前目标计算 · ");
    }
    auto &direction = cells[Direction];
    direction.text = directions.isEmpty() ? recommendation : directions.first();
    if (direction.text.isEmpty()) direction.text = "—";
    if (directions.size() > 1) direction.text += QString("（另有 %1 条）").arg(directions.size() - 1);
    appendUnique(directions, recommendation);
    direction.help = directions.join("\n");
    return cells;
}
