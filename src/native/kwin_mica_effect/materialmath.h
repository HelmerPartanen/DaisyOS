// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
#include <QImage>
#include <QRectF>
#include <array>
namespace DaisyMica {
// Texture pixel coordinates matching the desktop's UniformToFill / Uniform /
// Fill.
QRectF wallpaperCoordinates(const QRectF &global, const QRectF &output,
                            QSize image, const QString &stretch);
// Active palettes use RGBX64 to retain smooth gradients through upload.
// Indices: Base light/dark, Alt light/dark, solid light/dark, grain light/dark.
inline constexpr double GrainOpacity = .08;
// Half a logical pixel per grain texel; independent of wallpaper resolution.
inline constexpr double GrainTexelsPerLogicalPixel = 2.;
QImage soften(const QImage &source);
std::array<QImage, 8> variants(const QImage &soft, QColor light, QColor dark);
} // namespace DaisyMica
