// SPDX-License-Identifier: GPL-2.0-or-later
#include "daisy-material-server-protocol.h"
#include "materialmath.h"
#include <KConfigGroup>
#include <KSharedConfig>
#include <QDBusConnection>
#include <QDBusInterface>
#include <QDBusMessage>
#include <QDir>
#include <QFile>
#include <QFileSystemWatcher>
#include <QFutureWatcher>
#include <QImageReader>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLibrary>
#include <QStandardPaths>
#include <QtConcurrent>
#include <cmath>
#include <core/output.h>
#include <deque>
#include <dlfcn.h>
#include <effect/effect.h>
#include <effect/effecthandler.h>
#include <effect/effectwindow.h>
#include <epoxy/gl.h>
#include <map>
#include <scene/imageitem.h>
#include <scene/itemrenderer.h>
#include <scene/scene.h>
#include <scene/surfaceitem.h>
#include <scene/texture.h>
#include <scene/windowitem.h>
#include <wayland-server-core.h>
#include <wayland/display.h>
#include <wayland/surface.h>
#include <wayland_server.h>
#include <window.h>
#include <xcb/xcb.h>

using namespace KWin;
struct Palette {
  std::array<QImage, 8> images;
  std::array<std::shared_ptr<Texture>, 8> textures;
  QString stretch = "UniformToFill";
  bool valid = false;
};
struct PreparedPalettes {
  std::shared_ptr<Palette> common;
  QHash<QString, std::shared_ptr<Palette>> outputs;
};
struct MaterialState {
  uint32_t kind = 0, theme = 0;
  bool whole = true;
  QRegion region;
  int rectangles = 0;
};

// Borrow one renderer-owned texture per palette, never one allocation per
// window. SurfaceItem keeps a unique_ptr internally; release our alias before
// every replacement/destruction.
class MaterialItem final : public SurfaceItem {
public:
  MaterialItem(Item *parent, quint64 *uploads, bool grain = false)
      : SurfaceItem(parent), m_uploads(uploads), m_grain(grain) {
    if (grain)
      setOpacity(DaisyMica::GrainOpacity);
  }
  ~MaterialItem() override { m_texture.release(); }
  void configure(std::shared_ptr<Palette> palette, int variant,
                 QList<QRectF> rects, const QList<QRectF> &uvs,
                 const QPointF &desktop = {}) {
    QRectF bounds;
    for (const auto &rect : rects)
      bounds = bounds.united(rect);
    for (auto &rect : rects)
      rect.translate(-bounds.topLeft());
    if (!m_grain) {
      if (variant < 4) {
        if (!m_noise)
          m_noise = std::make_unique<MaterialItem>(this, m_uploads, true);
        QList<QRectF> noiseUvs;
        for (const auto &rect : rects)
          noiseUvs.append(rect.translated(bounds.topLeft() + desktop));
        m_noise->configure(palette, 6 + (variant & 1), rects, noiseUvs);
      } else
        m_noise.reset();
    }
    if (m_palette == palette && m_variant == variant &&
        QRectF(position(), size()) == bounds && m_rects == rects &&
        m_uvs == uvs)
      return;
    m_texture.release();
    m_palette = std::move(palette);
    m_variant = variant;
    m_rects = std::move(rects);
    m_uvs = uvs;
    m_shape = {};
    for (const auto &rect : m_rects)
      m_shape += RectF(rect);
    setPosition(bounds.topLeft());
    setSize(bounds.size());
    discardQuads();
    scheduleRepaint(boundingRect());
  }
  RegionF shape() const override { return m_shape; }
  RegionF opaque() const override { return m_grain ? RegionF() : m_shape; }

protected:
  void preprocess() override {
    if (!m_palette)
      return;
    // Warm every theme/variant/fallback once on first use, on the render
    // thread.
    for (int i = 0; i < 8; ++i)
      if (!m_palette->textures[i]) {
        m_palette->textures[i] =
            scene()->renderer()->createTexture(m_palette->images[i]);
        if (m_palette->textures[i])
          ++*m_uploads;
      }
    m_texture.release();
    m_texture.reset(m_palette->textures[m_variant].get());
  }
  void releaseResources() override { m_texture.release(); }
  WindowQuadList buildQuads() const override {
    WindowQuadList result;
    auto append = [&](const QRectF &rect, const QRectF &uv) {
      WindowQuad q;
      q[0] = WindowVertex(rect.topLeft(), uv.topLeft());
      q[1] = WindowVertex(rect.topRight(), uv.topRight());
      q[2] = WindowVertex(rect.bottomRight(), uv.bottomRight());
      q[3] = WindowVertex(rect.bottomLeft(), uv.bottomLeft());
      result.append(q);
    };
    // All disjoint rectangles on an output share a single scene item and
    // texture batch, including the fine grain. Rounded widgets must not create
    // one GPU draw and scene subtree per scanline.
    for (qsizetype i = 0; i < m_rects.size(); ++i) {
      const auto &rect = m_rects[i];
      const auto &uv = m_uvs[i];
      if (!m_grain) {
        append(rect, uv);
        continue;
      }
      constexpr double density = DaisyMica::GrainTexelsPerLogicalPixel;
      for (double y = 0; y < rect.height();) {
        const double ty = (uv.y() + y) * density -
                          std::floor((uv.y() + y) * density / 256.) * 256.;
        const double h = std::min((256. - ty) / density, rect.height() - y);
        for (double x = 0; x < rect.width();) {
          const double tx = (uv.x() + x) * density -
                            std::floor((uv.x() + x) * density / 256.) * 256.;
          const double w = std::min((256. - tx) / density, rect.width() - x);
          append(QRectF(rect.x() + x, rect.y() + y, w, h),
                 QRectF(tx, ty, w * density, h * density));
          x += w;
        }
        y += h;
      }
    }
    return result;
  }

private:
  std::shared_ptr<Palette> m_palette;
  int m_variant = -1;
  QList<QRectF> m_rects, m_uvs;
  RegionF m_shape;
  quint64 *m_uploads;
  bool m_grain = false;
  std::unique_ptr<MaterialItem> m_noise;
};

class DaisyMicaEffect;
struct SurfaceMaterial {
  DaisyMicaEffect *effect;
  wl_resource *resource;
  QPointer<SurfaceInterface> surface;
  MaterialState pending, current;
  QMetaObject::Connection commit, dying;
  int lastKind = -1, lastState = -1;
};

class DaisyMicaEffect final : public Effect {
  Q_OBJECT
  Q_CLASSINFO("D-Bus Interface", "org.daisyos.WindowMaterial1")
public:
  DaisyMicaEffect() {
    // Inert protocol resources can outlive the effect when users disable it.
    // Keep their tiny dispatch functions mapped until the compositor exits.
    Dl_info libraryInfo{};
    if (dladdr(reinterpret_cast<void *>(&bindManager), &libraryInfo) &&
        libraryInfo.dli_fname) {
      QLibrary library(QString::fromLocal8Bit(libraryInfo.dli_fname));
      library.setLoadHints(QLibrary::PreventUnloadHint);
      library.load();
    }
    m_palette = std::make_shared<Palette>();
    m_palette->images =
        DaisyMica::variants({}, QColor("#f2f2f2"), QColor("#202020"));
    if (waylandServer())
      m_global = wl_global_create(*waylandServer()->display(),
                                  &daisy_material_manager_v1_interface, 2, this,
                                  bindManager);
    connect(effects, &EffectsHandler::windowAdded, this,
            [this](EffectWindow *w) {
              watch(w);
              sync(w);
            });
    connect(effects, &EffectsHandler::windowDeleted, this,
            [this](EffectWindow *w) {
              m_frames.erase(w);
              m_watched.remove(w);
              m_x11States.erase(w);
            });
    connect(effects, &EffectsHandler::windowActivated, this,
            [this](EffectWindow *) { syncAll(); });
    connect(effects, &EffectsHandler::screenAdded, this,
            [this](LogicalOutput *output) {
              watchOutput(output);
              syncAll();
            });
    connect(effects, &EffectsHandler::screenRemoved, this,
            [this](LogicalOutput *) { syncAll(); });
    connect(effects, &EffectsHandler::xcbConnectionChanged, this, [this] {
      registerX11();
      syncAll();
    });
    connect(effects, &EffectsHandler::propertyNotify, this,
            [this](EffectWindow *w, long atom) {
              if (w && (atom == m_atom || atom == m_regionAtom)) {
                m_x11States.erase(w);
                sync(w);
              }
            });
    for (auto *output : effects->screens())
      watchOutput(output);
    const QString directory =
        QStandardPaths::writableLocation(QStandardPaths::GenericConfigLocation);
    m_descriptor = directory + "/daisyos-mica.json";
    m_files.addPath(directory);
    connect(&m_files, &QFileSystemWatcher::directoryChanged, this,
            [this] { readDescriptor(); });
    // Follow the existing power-profiles service without polling or spawning
    // commands.
    QDBusConnection::systemBus().connect(
        "net.hadess.PowerProfiles", "/net/hadess/PowerProfiles",
        "org.freedesktop.DBus.Properties", "PropertiesChanged", this,
        SLOT(powerChanged(QString, QVariantMap, QStringList)));
    QDBusInterface power(
        "net.hadess.PowerProfiles", "/net/hadess/PowerProfiles",
        "net.hadess.PowerProfiles", QDBusConnection::systemBus());
    m_powerSaver = power.property("ActiveProfile").toString() == "power-saver";
    registerX11();
    reconfigure(ReconfigureAll);
    readDescriptor();
    QDBusConnection::sessionBus().registerObject(
        "/DaisyOS/WindowMaterial", this,
        QDBusConnection::ExportScriptableSlots);
    qInfo() << "DaisyMica: initialized";
  }
  ~DaisyMicaEffect() override {
    QDBusConnection::sessionBus().unregisterObject("/DaisyOS/WindowMaterial");
    effects->makeOpenGLContextCurrent();
    for (auto query : m_gpuPending)
      glDeleteQueries(1, &query);
    m_frames.clear();
    for (auto &[resource, material] : m_surfaces) {
      QObject::disconnect(material->commit);
      QObject::disconnect(material->dying);
      daisy_material_surface_v1_send_applied(resource, material->current.kind,
                                             0);
      makeInert(resource);
    }
    m_surfaces.clear();
    static const struct daisy_material_manager_v1_interface inertManager = {
        destroyResource, inertGetMaterial};
    for (auto *r : std::as_const(m_managers))
      wl_resource_set_implementation(r, &inertManager, nullptr, nullptr);
    m_managers.clear();
    if (m_global)
      wl_global_destroy(m_global);
    if (m_atom)
      effects->removeSupportProperty("_DAISY_MATERIAL_V1", this);
    if (m_regionAtom)
      effects->removeSupportProperty("_DAISY_MATERIAL_REGION_V1", this);
  }
  static bool supported() { return effects->isOpenGLCompositing(); }
  bool isActive() const override { return !m_frames.empty() || m_measureGpu; }
  bool blocksDirectScanout() const override { return false; }
  int requestedEffectChainPosition() const override { return 98; }
  void reconfigure(ReconfigureFlags) override {
    auto config = KSharedConfig::openConfig("kwinrc");
    config->reparseConfiguration();
    KConfigGroup group(config, "Effect-daisymica");
    m_enabled = group.readEntry("Enabled", true);
    m_measureGpu = group.readEntry("MeasureGpuTime", false);
    m_rules = group.readEntry("Applications", QStringList{});
    m_x11States.clear();
    for (auto *w : effects->stackingOrder())
      watch(w);
    syncAll();
  }
  void prePaintWindow(RenderView *view, EffectWindow *w,
                      WindowPrePaintData &data) override {
    if (m_frames.contains(w)) {
      // WindowContainer clips the backdrop together with client content.
      // Preserve rounded-corner damage/occlusion handling used by DaisyFrame.
      data.setTranslucent();
      ++m_draws;
    }
    effects->prePaintWindow(view, w, data);
  }
  void paintScreen(const RenderTarget &target, const RenderViewport &viewport,
                   int mask, const Region &region,
                   LogicalOutput *screen) override {
    if (m_renderer.isEmpty())
      m_renderer = QString::fromLatin1(
          reinterpret_cast<const char *>(glGetString(GL_RENDERER)));
    if (!m_measureGpu || (!epoxy_has_gl_extension("GL_ARB_timer_query") &&
                          epoxy_gl_version() < 33)) {
      effects->paintScreen(target, viewport, mask, region, screen);
      return;
    }
    while (!m_gpuPending.empty()) {
      GLuint available = 0;
      glGetQueryObjectuiv(m_gpuPending.front(), GL_QUERY_RESULT_AVAILABLE,
                          &available);
      if (!available)
        break;
      GLuint64 nanos = 0;
      GLuint query = m_gpuPending.front();
      m_gpuPending.pop_front();
      glGetQueryObjectui64v(query, GL_QUERY_RESULT, &nanos);
      glDeleteQueries(1, &query);
      if (m_gpuSamples.size() == 512)
        m_gpuSamples.pop_front();
      m_gpuSamples.push_back(double(nanos) / 1e6);
    }
    GLint current = 0;
    glGetQueryiv(GL_TIME_ELAPSED, GL_CURRENT_QUERY, &current);
    GLuint query = 0;
    if (!current && m_gpuPending.size() < 16) {
      glGenQueries(1, &query);
      glBeginQuery(GL_TIME_ELAPSED, query);
    }
    effects->paintScreen(target, viewport, mask, region, screen);
    if (query) {
      glEndQuery(GL_TIME_ELAPSED);
      m_gpuPending.push_back(query);
    }
  }
  QString debug(const QString &) const override {
    QJsonArray windows;
    QJsonArray allWindows;
    for (auto *w : effects->stackingOrder())
      if (w->isNormalWindow() || w->isDialog())
        allWindows.append(QJsonObject{{"caption", w->caption()},
                                      {"appId", w->window()->resourceClass()}});
    for (const auto &[w, frame] : m_frames)
      windows.append(QJsonObject{{"caption", w->caption()},
                                 {"appId", w->window()->resourceClass()},
                                 {"pieces", int(frame.items.size())},
                                 {"fallback", frame.fallback},
                                 {"fallbackReason", frame.fallbackReason}});
    qint64 bytes = 0;
    QSet<Palette *> counted;
    auto count = [&](const std::shared_ptr<Palette> &palette) {
      if (counted.contains(palette.get()))
        return;
      counted.insert(palette.get());
      for (const auto &i : palette->images)
        bytes += i.sizeInBytes();
    };
    count(m_palette);
    for (const auto &palette : m_outputPalettes)
      count(palette);
    auto samples = m_gpuSamples;
    std::sort(samples.begin(), samples.end());
    const double p95 =
        samples.empty()
            ? 0
            : samples[std::min(samples.size() - 1,
                               size_t(std::ceil(samples.size() * .95)) - 1)];
    return QString::fromUtf8(
        QJsonDocument(QJsonObject{{"version", 1},
                                  {"cacheBuilds", qint64(m_builds)},
                                  {"textureUploads", qint64(m_uploads)},
                                  {"sourceBytes", bytes},
                                  {"materialDraws", qint64(m_draws)},
                                  {"renderer", m_renderer},
                                  {"gpuSamples", int(samples.size())},
                                  {"gpuP95Ms", p95},
                                  {"enabled", m_enabled},
                                  {"powerSaver", m_powerSaver},
                                  {"generation", m_generation},
                                  {"windows", windows},
                                  {"allWindows", allWindows}})
            .toJson(QJsonDocument::Compact));
  }
  void syncAll() {
    for (auto *w : effects->stackingOrder())
      sync(w);
  }
  void syncSurface(SurfaceInterface *s) {
    for (auto *w : effects->stackingOrder())
      if (w->surface() == s)
        sync(w);
  }
public Q_SLOTS:
  Q_SCRIPTABLE bool ResetGpuTimings() {
    effects->makeOpenGLContextCurrent();
    for (auto query : m_gpuPending)
      glDeleteQueries(1, &query);
    m_gpuPending.clear();
    m_gpuSamples.clear();
    return true;
  }
  // Explicit application-wide opt-in for toolkits without public Wayland
  // handles. This is deliberately separate from the per-surface native
  // protocol.
  Q_SCRIPTABLE bool SetApplicationMaterial(const QString &appId, uint kind,
                                           uint theme) {
    if (appId.isEmpty() || appId.size() > 255 || kind > 2 || theme > 2)
      return false;
    MaterialState state;
    state.kind = kind;
    state.theme = theme;
    m_appRequests[appId] = state;
    m_x11States.clear();
    syncAll();
    return true;
  }
  Q_SCRIPTABLE bool ClearApplicationMaterial(const QString &appId) {
    m_appRequests.erase(appId);
    m_x11States.clear();
    syncAll();
    return true;
  }
private Q_SLOTS:
  void powerChanged(const QString &interface, const QVariantMap &changed,
                    const QStringList &) {
    if (interface == "net.hadess.PowerProfiles" &&
        changed.contains("ActiveProfile")) {
      m_powerSaver = changed.value("ActiveProfile").toString() == "power-saver";
      syncAll();
    }
  }

private:
  struct Frame {
    std::vector<std::unique_ptr<MaterialItem>> items;
    bool fallback = false;
    QString fallbackReason;
  };
  void watchOutput(LogicalOutput *output) {
    connect(output, &LogicalOutput::geometryChanged, this,
            [this] { syncAll(); });
  }
  void watch(EffectWindow *w) {
    if (m_watched.contains(w))
      return;
    m_watched.insert(w);
    auto *window = w->window();
    connect(window, &Window::frameGeometryChanged, this,
            [this, w] { sync(w); });
    connect(window, &Window::clientGeometryChanged, this,
            [this, w] { sync(w); });
    connect(window, &Window::activeChanged, this, [this, w] { sync(w); });
    connect(window, &Window::fullScreenChanged, this, [this, w] { sync(w); });
    connect(window, &Window::windowClassChanged, this, [this, w] {
      m_x11States.erase(w);
      sync(w);
    });
  }
  SurfaceMaterial *surfaceMaterial(EffectWindow *w) {
    for (auto &[r, s] : m_surfaces)
      if (s->surface == w->surface())
        return s.get();
    return nullptr;
  }
  MaterialState state(EffectWindow *w) {
    if (auto *s = surfaceMaterial(w))
      return s->current;
    MaterialState result;
    bool explicitRequest = false;
    if (w->isX11Client()) {
      if (auto cached = m_x11States.find(w); cached != m_x11States.end())
        return cached->second;
    }
    if (m_atom && w->isX11Client() && w->windowId() &&
        effects->xcbConnection()) {
      auto *c = effects->xcbConnection();
      auto *reply =
          xcb_get_property_reply(c,
                                 xcb_get_property(c, 0, w->windowId(), m_atom,
                                                  XCB_ATOM_CARDINAL, 0, 3),
                                 nullptr);
      if (reply && reply->format == 32 &&
          xcb_get_property_value_length(reply) == 12) {
        auto *p = static_cast<uint32_t *>(xcb_get_property_value(reply));
        if (p[0] == 1 && p[1] <= 2 && p[2] <= 2) {
          result.kind = p[1];
          result.theme = p[2];
          explicitRequest = true;
        }
      }
      free(reply);
      reply = xcb_get_property_reply(
          c,
          xcb_get_property(c, 0, w->windowId(), m_regionAtom, XCB_ATOM_CARDINAL,
                           0, 1024),
          nullptr);
      if (reply && reply->type == XCB_ATOM_CARDINAL && reply->format == 32 &&
          xcb_get_property_value_length(reply) % 16 == 0) {
        result.whole = false;
        auto *p = static_cast<int32_t *>(xcb_get_property_value(reply));
        int n = xcb_get_property_value_length(reply) / 4;
        for (int i = 0; i + 3 < n; i += 4)
          if (p[i + 2] > 0 && p[i + 3] > 0)
            result.region += QRect(p[i], p[i + 1], std::min(p[i + 2], 32768),
                                   std::min(p[i + 3], 32768));
      }
      free(reply);
    }
    // Exact application identifiers only, no title guessing and no forced
    // transparency.
    const QString appId = w->window()->resourceClass();
    if (!explicitRequest) {
      if (auto request = m_appRequests.find(appId);
          request != m_appRequests.end())
        result = request->second;
      else if (!result.kind && m_rules.contains(appId))
        result.kind = 1;
    }
    if (w->isX11Client())
      m_x11States[w] = result;
    return result;
  }
  void sync(EffectWindow *w) {
    if (!w || !w->windowItem())
      return;
    MaterialState request = state(w);
    const bool panel =
        surfaceMaterial(w) && w->window()->inherits("KWin::LayerShellV1Window");
    const bool eligible =
        (w->isNormalWindow() || w->isDialog() || panel) && request.kind;
    if (!eligible) {
      m_frames.erase(w);
      notify(w, 0, 0);
      return;
    }
    auto *window = w->window();
    const bool policyFallback =
        !m_enabled || !m_transparency || m_highContrast || m_powerSaver ||
        (!panel && !window->isActive()) || window->isFullScreen();
    // Fullscreen clients draw their own fallback, allowing direct scanout.
    if (window->isFullScreen() && surfaceMaterial(w)) {
      m_frames.erase(w);
      notify(w, request.kind, 0);
      return;
    }
    const bool dark = request.theme == 2 || (request.theme == 0 && m_dark);
    auto &frame = m_frames[w];
    frame.fallback = true;
    frame.fallbackReason = !m_enabled               ? "disabled"
                           : m_highContrast         ? "high-contrast"
                           : !m_transparency        ? "transparency-disabled"
                           : m_powerSaver           ? "power-saver"
                           : window->isFullScreen() ? "fullscreen"
                           : (!panel && !window->isActive())
                               ? "inactive"
                               : "source-unavailable";
    const QRectF client = window->clientGeometry();
    QRegion region = request.whole
                         ? QRegion(QRect(QPoint(0, 0), client.size().toSize()))
                         : request.region;
    struct Piece {
      QList<QRectF> rects, uvs;
      std::shared_ptr<Palette> palette;
      int variant;
    };
    std::vector<Piece> pieces;
    for (auto *output : effects->screens()) {
      const auto palette = m_outputPalettes.value(output->name(), m_palette);
      const bool fallback = policyFallback || !palette->valid;
      const int variant =
          fallback ? 4 + int(dark) : (request.kind == 2 ? 2 : 0) + int(dark);
      const QRectF bounds = QRect(output->geometry());
      Piece piece{{}, {}, palette, variant};
      for (const QRect &r : region) {
        QRectF global = QRectF(r)
                            .translated(client.topLeft())
                            .intersected(client)
                            .intersected(bounds);
        if (global.isEmpty())
          continue;
        QRectF uv = fallback
                        ? QRectF(0, 0, 1, 1)
                        : DaisyMica::wallpaperCoordinates(
                              global, bounds, palette->images[variant].size(),
                              palette->stretch);
        piece.rects.append(
            global.translated(-window->frameGeometry().topLeft()));
        piece.uvs.append(uv);
        frame.fallback &= fallback;
      }
      if (!piece.rects.isEmpty())
        pieces.push_back(std::move(piece));
    }
    while (frame.items.size() > pieces.size())
      frame.items.pop_back();
    while (frame.items.size() < pieces.size()) {
      auto item = std::make_unique<MaterialItem>(
          w->windowItem()->windowContainer(), &m_uploads);
      // Non-negative children inherit WindowContainer's rounded clip. Place
      // the backdrop before the client in the same stacking band; negative
      // children are traversed before the container's clip is pushed.
      item->setZ(0);
      if (w->windowItem()->surfaceItem())
        item->stackBefore(w->windowItem()->surfaceItem());
      frame.items.push_back(std::move(item));
    }
    for (size_t i = 0; i < pieces.size(); ++i)
      frame.items[i]->configure(pieces[i].palette, pieces[i].variant,
                                pieces[i].rects, pieces[i].uvs,
                                window->frameGeometry().topLeft());
    if (!frame.fallback)
      frame.fallbackReason.clear();
    notify(w, request.kind, frame.fallback ? 2 : 1);
  }
  void notify(EffectWindow *w, int kind, int state) {
    if (auto *s = surfaceMaterial(w);
        s && (s->lastKind != kind || s->lastState != state)) {
      daisy_material_surface_v1_send_applied(s->resource, kind, state);
      s->lastKind = kind;
      s->lastState = state;
    }
  }
  void registerX11() {
    if (!effects->xcbConnection())
      return;
    m_atom = effects->announceSupportProperty("_DAISY_MATERIAL_V1", this);
    m_regionAtom =
        effects->announceSupportProperty("_DAISY_MATERIAL_REGION_V1", this);
  }
  void readDescriptor() {
    QFile file(m_descriptor);
    if (!file.open(QIODevice::ReadOnly))
      return;
    const QByteArray bytes = file.read(1024 * 1024);
    if (bytes == m_lastDescriptor)
      return;
    auto doc = QJsonDocument::fromJson(bytes);
    if (!doc.isObject())
      return;
    auto o = doc.object();
    if (o["version"].toInt() != 1)
      return;
    m_lastDescriptor = bytes;
    m_dark = o["dark"].toBool(true);
    m_highContrast = o["highContrast"].toBool();
    m_transparency = o["transparency"].toBool(true);
    const QString generation = o["generation"].toString();
    // Policy changes never rebuild the source or upload textures.
    if (generation == m_generation) {
      syncAll();
      return;
    }
    m_generation = generation;
    ++m_serial;
    m_nextSource = o;
    if (!m_loading)
      startPalette();
    syncAll();
  }
  void startPalette() {
    m_loading = true;
    const quint64 serial = m_serial;
    const auto o = m_nextSource;
    QColor light(o["lightTint"].toString("#f2f2f2")),
        dark(o["darkTint"].toString("#171717"));
    if (!light.isValid())
      light = QColor("#f2f2f2");
    if (!dark.isValid())
      dark = QColor("#171717");
    auto *watcher = new QFutureWatcher<PreparedPalettes>(this);
    connect(watcher, &QFutureWatcherBase::finished, this,
            [this, watcher, serial] {
              auto prepared = watcher->result();
              watcher->deleteLater();
              m_loading = false;
              if (serial != m_serial) {
                startPalette();
                return;
              }
              effects->makeOpenGLContextCurrent();
              m_palette = std::move(prepared.common);
              m_outputPalettes = std::move(prepared.outputs);
              ++m_builds;
              syncAll();
            });
    watcher->setFuture(QtConcurrent::run([o, light, dark] {
      PreparedPalettes result;
      QHash<QString, std::shared_ptr<Palette>> shared;
      auto prepare = [&](QJsonObject descriptor) {
        const QString image = descriptor["image"].toString(),
                      solid = descriptor["solid"].toString(),
                      stretch = descriptor["stretch"].toString(
                          o["stretch"].toString("UniformToFill"));
        const QString key = image + '\n' + solid + '\n' + stretch;
        if (shared.contains(key))
          return shared.value(key);
        auto palette = std::make_shared<Palette>();
        palette->stretch = stretch;
        QImage source;
        if (QColor color(solid); color.isValid()) {
          source = QImage(1, 1, QImage::Format_RGB32);
          source.fill(color);
        } else if (!image.isEmpty()) {
          QImageReader reader(image);
          auto size = reader.size();
          if (!size.isEmpty() && size.width() <= 32768 &&
              size.height() <= 32768) {
            if (size.width() > 512 || size.height() > 512) {
              size.scale(512, 512, Qt::KeepAspectRatio);
              reader.setScaledSize(size);
            }
            source = reader.read();
          }
        }
        palette->valid = !source.isNull();
        palette->images =
            DaisyMica::variants(DaisyMica::soften(source), light, dark);
        shared.insert(key, palette);
        return palette;
      };
      result.common = prepare(o);
      const auto outputs = o["outputs"].toArray();
      for (qsizetype i = 0; i < std::min<qsizetype>(outputs.size(), 32); ++i) {
        auto descriptor = outputs[i].toObject();
        const QString name = descriptor["name"].toString();
        if (!name.isEmpty())
          result.outputs.insert(name, prepare(descriptor));
      }
      return result;
    }));
  }
  static void destroyResource(wl_client *, wl_resource *r) {
    wl_resource_destroy(r);
  }
  static void makeInert(wl_resource *resource) {
    static const struct daisy_material_surface_v1_interface inert = {
        destroyResource,
        [](wl_client *, wl_resource *r, uint32_t kind, uint32_t) {
          daisy_material_surface_v1_send_applied(r, kind <= 2 ? kind : 0, 0);
        },
        [](wl_client *, wl_resource *, uint32_t) {},
        [](wl_client *, wl_resource *, int32_t, int32_t, int32_t, int32_t) {}};
    wl_resource_set_implementation(resource, &inert, nullptr, nullptr);
  }
  static void inertGetMaterial(wl_client *client, wl_resource *manager,
                               uint32_t id, wl_resource *) {
    auto *resource =
        wl_resource_create(client, &daisy_material_surface_v1_interface,
                           wl_resource_get_version(manager), id);
    if (!resource) {
      wl_client_post_no_memory(client);
      return;
    }
    makeInert(resource);
    daisy_material_surface_v1_send_applied(resource, 0, 0);
  }
  static void bindManager(wl_client *client, void *data, uint32_t version,
                          uint32_t id) {
    auto *self = static_cast<DaisyMicaEffect *>(data);
    auto *r = wl_resource_create(client, &daisy_material_manager_v1_interface,
                                 std::min(version, 2u), id);
    if (!r) {
      wl_client_post_no_memory(client);
      return;
    }
    static const struct daisy_material_manager_v1_interface impl = {
        destroyResource, getMaterial};
    self->m_managers.insert(r);
    wl_resource_set_implementation(r, &impl, self, [](wl_resource *r) {
      static_cast<DaisyMicaEffect *>(wl_resource_get_user_data(r))
          ->m_managers.remove(r);
    });
  }
  static void getMaterial(wl_client *client, wl_resource *manager, uint32_t id,
                          wl_resource *surface) {
    auto *self =
        static_cast<DaisyMicaEffect *>(wl_resource_get_user_data(manager));
    auto *s = SurfaceInterface::get(surface);
    bool duplicate = false;
    for (auto &[r, m] : self->m_surfaces)
      if (m->surface == s)
        duplicate = true;
    if (!s || duplicate || wl_resource_get_client(surface) != client) {
      wl_resource_post_error(manager, 0,
                             "invalid or duplicate material surface");
      return;
    }
    auto *r = wl_resource_create(client, &daisy_material_surface_v1_interface,
                                 wl_resource_get_version(manager), id);
    if (!r) {
      wl_client_post_no_memory(client);
      return;
    }
    auto m = std::make_unique<SurfaceMaterial>();
    m->effect = self;
    m->resource = r;
    m->surface = s;
    static const struct daisy_material_surface_v1_interface impl = {
        destroyResource, setKind, clearRegion, addRect};
    auto *ptr = m.get();
    self->m_surfaces.emplace(r, std::move(m));
    wl_resource_set_implementation(r, &impl, ptr, [](wl_resource *r) {
      auto *m = static_cast<SurfaceMaterial *>(wl_resource_get_user_data(r));
      auto *effect = m->effect;
      auto surface = m->surface;
      QObject::disconnect(m->commit);
      QObject::disconnect(m->dying);
      effect->m_surfaces.erase(r);
      if (surface)
        effect->syncSurface(surface);
    });
    ptr->commit = connect(s, &SurfaceInterface::committed, self, [self, ptr] {
      ptr->current = ptr->pending;
      self->syncSurface(ptr->surface);
    });
    ptr->dying =
        connect(s, &QObject::destroyed, self, [r] { wl_resource_destroy(r); });
    daisy_material_surface_v1_send_applied(r, 0, 0);
  }
  static void setKind(wl_client *, wl_resource *r, uint32_t kind,
                      uint32_t theme) {
    if (kind > 2 || theme > 2) {
      wl_resource_post_error(r, 0, "invalid material or theme");
      return;
    }
    auto &m = *static_cast<SurfaceMaterial *>(wl_resource_get_user_data(r));
    m.pending.kind = kind;
    m.pending.theme = theme;
  }
  static void clearRegion(wl_client *, wl_resource *r, uint32_t whole) {
    auto &m = *static_cast<SurfaceMaterial *>(wl_resource_get_user_data(r));
    m.pending.whole = whole != 0;
    m.pending.region = {};
    m.pending.rectangles = 0;
  }
  static void addRect(wl_client *, wl_resource *r, int32_t x, int32_t y,
                      int32_t width, int32_t height) {
    auto &m = *static_cast<SurfaceMaterial *>(wl_resource_get_user_data(r));
    if (++m.pending.rectangles >
            (wl_resource_get_version(r) >= 2 ? 4096 : 256) ||
        width < 0 || height < 0 || width > 32768 || height > 32768 ||
        std::abs(int64_t(x)) > 32768 || std::abs(int64_t(y)) > 32768) {
      wl_resource_post_error(r, 0, "invalid material rectangle");
      return;
    }
    m.pending.whole = false;
    if (width && height)
      m.pending.region += QRect(x, y, width, height);
  }
  wl_global *m_global = nullptr;
  QSet<wl_resource *> m_managers;
  std::map<wl_resource *, std::unique_ptr<SurfaceMaterial>> m_surfaces;
  std::map<EffectWindow *, Frame> m_frames;
  std::map<EffectWindow *, MaterialState> m_x11States;
  std::map<QString, MaterialState> m_appRequests;
  QSet<EffectWindow *> m_watched;
  std::shared_ptr<Palette> m_palette;
  QHash<QString, std::shared_ptr<Palette>> m_outputPalettes;
  QFileSystemWatcher m_files;
  QString m_descriptor, m_generation;
  QByteArray m_lastDescriptor;
  QJsonObject m_nextSource;
  bool m_loading = false;
  bool m_measureGpu = false;
  QString m_renderer;
  std::deque<GLuint> m_gpuPending;
  std::deque<double> m_gpuSamples;
  QStringList m_rules;
  bool m_enabled = true, m_dark = true, m_highContrast = false,
       m_transparency = true, m_powerSaver = false;
  xcb_atom_t m_atom = 0, m_regionAtom = 0;
  quint64 m_serial = 0, m_builds = 0, m_uploads = 0, m_draws = 0;
};
KWIN_EFFECT_FACTORY_SUPPORTED(DaisyMicaEffect, "metadata.json",
                              return DaisyMicaEffect::supported();)
#include "micaeffect.moc"
