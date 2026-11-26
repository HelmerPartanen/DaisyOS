// SPDX-License-Identifier: GPL-2.0-or-later
#include "materialmath.h"
#include <algorithm>
#include <cmath>
namespace DaisyMica {
QRectF wallpaperCoordinates(const QRectF &global, const QRectF &output,
                            QSize image, const QString &stretch) {
  if (output.isEmpty() || image.isEmpty())
    return {};
  double sx = output.width() / image.width(),
         sy = output.height() / image.height();
  if (stretch != "Fill")
    sx = sy = stretch == "Uniform" ? std::min(sx, sy) : std::max(sx, sy);
  const QPointF origin =
      output.center() - QPointF(image.width() * sx, image.height() * sy) / 2;
  return {(global.x() - origin.x()) / sx, (global.y() - origin.y()) / sy,
          global.width() / sx, global.height() / sy};
}
QImage soften(const QImage &source) {
  if (source.isNull())
    return {};
  // Strong low-pass filter at bounded resolution. No work depends on window
  // size.
  QSize size = source.size();
  size.scale(512, 512, Qt::KeepAspectRatio);
  if (source.width() <= 512 && source.height() <= 512)
    size = source.size();
  QImage image =
      source.convertToFormat(QImage::Format_RGBX64)
          .scaled(size, Qt::IgnoreAspectRatio, Qt::SmoothTransformation);
  // Keep all intermediate channels at 16 bits. Quantizing every blur pass at
  // 8 bits biases dark gradients and creates visible terraces after tinting.
  for (int pass = 0; pass < 3; ++pass) {
    const int radius =
        std::max(1, std::max(image.width(), image.height()) / 24);
    QImage temp(image.size(), QImage::Format_RGBX64),
        result(image.size(), QImage::Format_RGBX64);
    for (int axis = 0; axis < 2; ++axis) {
      const QImage &input = axis ? temp : image;
      QImage &out = axis ? result : temp;
      const int length = axis ? image.height() : image.width(),
                lines = axis ? image.width() : image.height();
      for (int line = 0; line < lines; ++line) {
        auto pixel = [&](int p) {
          const int x = axis ? line : std::clamp(p, 0, length - 1);
          const int y = axis ? std::clamp(p, 0, length - 1) : line;
          return reinterpret_cast<const QRgba64 *>(input.constScanLine(y))[x];
        };
        qint64 r = 0, g = 0, b = 0;
        for (int k = -radius; k <= radius; ++k) {
          auto c = pixel(k);
          r += c.red();
          g += c.green();
          b += c.blue();
        }
        const int n = 2 * radius + 1;
        for (int p = 0; p < length; ++p) {
          const int x = axis ? line : p, y = axis ? p : line;
          reinterpret_cast<QRgba64 *>(out.scanLine(y))[x] = QRgba64::fromRgba64(
              (r + n / 2) / n, (g + n / 2) / n, (b + n / 2) / n, 65535);
          auto remove = pixel(p - radius), add = pixel(p + radius + 1);
          r += int(add.red()) - remove.red();
          g += int(add.green()) - remove.green();
          b += int(add.blue()) - remove.blue();
        }
      }
    }
    image = std::move(result);
  }
  return image;
}
std::array<QImage, 8> variants(const QImage &soft, QColor light, QColor dark) {
  std::array<QImage, 8> result;
  const QImage source = soft.convertToFormat(QImage::Format_RGBX64);
  for (int v = 0; v < 4; ++v) {
    const QColor tint = (v & 1) ? dark : light;
    QImage image(source.isNull() ? QSize(1, 1) : source.size(),
                 QImage::Format_RGBX64);
    image.fill(tint);
    const double weight = v >= 2 ? .25 : .13;
    for (int y = 0; y < source.height(); ++y) {
      const auto *input =
          reinterpret_cast<const QRgba64 *>(source.constScanLine(y));
      auto *line = reinterpret_cast<QRgba64 *>(image.scanLine(y));
      for (int x = 0; x < source.width(); ++x) {
        const auto c = input[x];
        const double r = c.red() / 257., g = c.green() / 257.,
                     b = c.blue() / 257.;
        const double l = .2126 * r + .7152 * g + .0722 * b;
        // Transfer chroma, not wallpaper brightness. Black, gray and white all
        // yield the same neutral theme base; saturated wallpaper retains hue.
        // Scale the whole color vector to the available gamut, avoiding hue
        // shifts from independent channel clipping near white or black.
        const double delta[] = {(r - l) * weight, (g - l) * weight,
                                (b - l) * weight};
        const double base[] = {double(tint.red()), double(tint.green()),
                               double(tint.blue())};
        double pressure = 0.;
        for (int i = 0; i < 3; ++i)
          if (delta[i] > 0)
            pressure =
                std::max(pressure, delta[i] / std::max(1., 255. - base[i]));
          else if (delta[i] < 0)
            pressure = std::max(pressure, -delta[i] / std::max(1., base[i]));
        const double gamut = 1. / (1. + pressure);
        auto channel = [&](int i) {
          return quint16(std::clamp(
              std::lround((base[i] + gamut * delta[i]) * 257.), 0l, 65535l));
        };
        line[x] =
            QRgba64::fromRgba64(channel(0), channel(1), channel(2), 65535);
      }
    }
    result[v] = std::move(image);
  }
  for (int theme = 0; theme < 2; ++theme) {
    const QColor tint = theme ? dark : light;
    result[4 + theme] = QImage(1, 1, QImage::Format_RGB32);
    result[4 + theme].fill(tint);
    // Fine stationary grain is independent of wallpaper resolution. The scene
    // repeats this tile at half a logical pixel per texel, never stretches it to
    // the output. Low-opacity blending also dithers final 8-bit scanout.
    QImage grain(256, 256, QImage::Format_RGB32);
    const int amplitude =
        std::min({20, tint.red(), tint.green(), tint.blue(), 255 - tint.red(),
                  255 - tint.green(), 255 - tint.blue()});
    for (int y = 0; y < grain.height(); ++y) {
      auto *line = reinterpret_cast<QRgb *>(grain.scanLine(y));
      for (int x = 0; x < grain.width(); ++x) {
        quint32 hash = quint32(y * 256 + x) + 0x9e3779b9u;
        hash = (hash ^ (hash >> 16)) * 0x7feb352du;
        hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
        hash ^= hash >> 16;
        const int noise = int(hash % (2 * amplitude + 1)) - amplitude;
        line[x] =
            qRgb(tint.red() + noise, tint.green() + noise, tint.blue() + noise);
      }
    }
    result[6 + theme] = std::move(grain);
  }
  return result;
}
} // namespace DaisyMica
