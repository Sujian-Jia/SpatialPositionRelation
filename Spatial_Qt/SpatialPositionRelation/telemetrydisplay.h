#pragma once
#include <QJsonArray>
#include <QJsonObject>
#include <QStringList>

namespace TelemetryDisplay {
QStringList headers();
QStringList headerHelp();
QStringList row(const QJsonObject &sensor, const QString &name, const QString &chaserCraftId, bool predicting);
QStringList warningRow(const QJsonObject &condition, const QString &name, bool predicted);
QString illuminationHelp(const QJsonObject &sensor);
}
