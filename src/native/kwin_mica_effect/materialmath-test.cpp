// SPDX-License-Identifier: GPL-2.0-or-later
#include "materialmath.h"
#include <QCoreApplication>
#include <QPainter>
#include <cstdlib>
#include <iostream>
static void check(bool value, const char *message) {
  if (!value) {
    std::cerr << message << '\n';
    std::exit(1);
  }
}
int main(int argc, char **argv) {
  QCoreApplication app(argc, argv);
  const QRectF output(-1920, 0, 1920, 1080), a(-1800, 100, 400, 300),
      b(-1600, 100, 400, 300);
  auto ua =
      DaisyMica::wallpaperCoordinates(a, output, {512, 512}, "UniformToFill");
  auto ub =
      DaisyMica::wallpaperCoordinates(b, output, {512, 512}, "UniformToFill");
  check(std::abs(ub.x() - ua.x() - 200. / 3.75) < .001,
        "wallpaper must stay desktop anchored");
  check(ua.width() == ub.width(), "moving must not resize sampling");
  QImage source(1200, 800, QImage::Format_RGB32);
  for (int y = 0; y < 800; ++y)
    for (int x = 0; x < 1200; ++x)
      source.setPixel(x, y, x < 600 ? qRgb(255, 0, 0) : qRgb(0, 0, 255));
  auto soft = DaisyMica::soften(source);
  check(soft.width() == 512 && soft.height() <= 512, "bounded source");
  auto v = DaisyMica::variants(soft, QColor("#f2f2f2"), QColor("#202020"));
  check(qRed(v[0].pixel(10, 10)) > qRed(v[0].pixel(500, 10)),
        "spatial color must survive");
  check(qRed(v[2].pixel(10, 10)) - qBlue(v[2].pixel(10, 10)) >
            qRed(v[0].pixel(10, 10)) - qBlue(v[0].pixel(10, 10)),
        "Alt must have stronger wallpaper coloration");
  check(v[4].size() == QSize(1, 1) && v[5].size() == QSize(1, 1),
        "fallback must be solid");
  check(v[4].pixelColor(0, 0) == QColor("#f2f2f2"), "light fallback");
  check(!v[0].hasAlphaChannel(), "Mica must be opaque");
  // Achromatic wallpaper brightness must not leak into the theme base.
  QImage neutral(256, 32, QImage::Format_RGB32);
  for (int y = 0; y < neutral.height(); ++y)
    for (int x = 0; x < neutral.width(); ++x)
      neutral.setPixel(x, y, qRgb(x, x, x));
  auto neutralPalettes = DaisyMica::variants(
      DaisyMica::soften(neutral), QColor("#f2f2f2"), QColor("#202020"));
  for (int variant = 0; variant < 4; ++variant)
    for (int x = 0; x < 256; ++x)
      check(neutralPalettes[variant].pixelColor(x, 16) ==
                ((variant & 1) ? QColor("#202020") : QColor("#f2f2f2")),
            "black/gray/white must produce the same neutral material");
  check(soft.format() == QImage::Format_RGBX64 &&
            v[0].format() == QImage::Format_RGBX64,
        "filtering and uploaded palettes must retain 16-bit precision");
  QImage ramp(512, 32, QImage::Format_RGBX64);
  for (int y = 0; y < ramp.height(); ++y) {
    auto *line = reinterpret_cast<QRgba64 *>(ramp.scanLine(y));
    for (int x = 0; x < ramp.width(); ++x)
      line[x] = QRgba64::fromRgba64(12000 + x * 40, 18000, 32000, 65535);
  }
  auto gradient = DaisyMica::variants(DaisyMica::soften(ramp),
                                      QColor("#f2f2f2"), QColor("#202020"));
  int changes = 0;
  auto *row = reinterpret_cast<const QRgba64 *>(gradient[1].constScanLine(16));
  for (int x = 1; x < 512; ++x)
    changes += row[x].red() != row[x - 1].red();
  check(changes > 450, "smooth palette must retain sub-8-bit gradient steps");
  check(v[6] ==
            DaisyMica::variants(soft, QColor("#f2f2f2"), QColor("#202020"))[6],
        "grain must be deterministic, never animated");
  check(v[6].pixel(1, 1) != v[6].pixel(2, 1),
        "grain must contain fine variation");
  if (argc > 1) {
    // Render an enlarged chromatic ramp through the same shared noise blend.
    QImage preview(1024, 256, QImage::Format_RGBX64);
    QPainter painter(&preview);
    painter.setRenderHint(QPainter::SmoothPixmapTransform);
    painter.drawImage(preview.rect(), gradient[1]);
    painter.setOpacity(DaisyMica::GrainOpacity);
    const int grainTile = int(256 / DaisyMica::GrainTexelsPerLogicalPixel);
    for (int y = 0; y < preview.height(); y += grainTile)
      for (int x = 0; x < preview.width(); x += grainTile)
        painter.drawImage(QRect(x, y, grainTile, grainTile), gradient[7]);
    painter.end();
    if (argc > 2) {
      const auto wallpaper =
          DaisyMica::soften(QImage(QString::fromLocal8Bit(argv[2])));
      check(!wallpaper.isNull(), "load comparison wallpaper");
      auto palettes =
          DaisyMica::variants(wallpaper, QColor("#f2f2f2"), QColor("#171717"));
      QImage old = wallpaper.convertToFormat(QImage::Format_RGB32);
      for (int y = 0; y < old.height(); ++y) {
        auto *line = reinterpret_cast<QRgb *>(old.scanLine(y));
        for (int x = 0; x < old.width(); ++x) {
          const auto c = line[x];
          const double l =
              .2126 * qRed(c) + .7152 * qGreen(c) + .0722 * qBlue(c);
          auto blend = [&](int value) {
            return int(std::lround(23 * .87 + (.75 * value + .25 * l) * .13));
          };
          line[x] = qRgb(blend(qRed(c)), blend(qGreen(c)), blend(qBlue(c)));
        }
      }
      QImage comparison(1920, 540, QImage::Format_RGBX64);
      QPainter draw(&comparison);
      draw.setRenderHint(QPainter::SmoothPixmapTransform);
      draw.drawImage(QRect(0, 0, 960, 540), old);
      draw.drawImage(QRect(960, 0, 960, 540), palettes[1]);
      draw.setClipRect(QRect(960, 0, 960, 540));

      draw.setOpacity(DaisyMica::GrainOpacity);
      for (int y = 0; y < 540; y += grainTile)
        for (int x = 960; x < 1920; x += grainTile)
          draw.drawImage(QRect(x, y, grainTile, grainTile), palettes[7]);
      draw.end();
      check(comparison.save(QString::fromLocal8Bit(argv[1]) + ".wallpaper.png"),
            "save wallpaper comparison");
    }
    check(preview.save(QString::fromLocal8Bit(argv[1])),
          "save rendered gradient");
  }
  std::cout << "PASS: Mica mapping, 16-bit gradients, neutral suppression, "
               "chroma, grain and fallback\n";
}
