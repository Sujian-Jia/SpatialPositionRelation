#pragma once
#include <QJsonObject>
#include <QStringList>
#include <array>

namespace TelemetryDisplay {
enum Column { Sensor, SunIncidence, VisibleArea, Occlusion, Blockers, ForecastInterval, Direction, ColumnCount };

struct Cell {
    QString text;
    QString help;
    bool warning = false;
};
using Row = std::array<Cell, ColumnCount>;

QStringList headers();
QStringList headerHelp();
Row row(const QJsonObject &sensor, const QString &name, const QString &chaserCraftId, bool predicting);
}
