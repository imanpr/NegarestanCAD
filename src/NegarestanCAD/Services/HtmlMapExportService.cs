using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// تولید فایل نقشه تعاملی تک‌فایلی HTML جهت ارسال در واتساپ، ایتا یا تلگرام
/// بدون نیاز به نصب برنامه روی موبایل — شامل لایه ماهواره‌ای، لیست پلاک‌ها و لینک مستقیم گوگل‌مپ
/// </summary>
public static class HtmlMapExportService
{
    public static void ExportInteractiveHtmlMap(
        string htmlPath,
        string projectTitle,
        IReadOnlyList<SurveyFeature> features,
        bool useGround,
        bool persianDigits)
    {
        var inv = CultureInfo.InvariantCulture;
        var visible = features.Where(f => f.IsVisible && f.Points.Count >= 2).ToList();

        var dtoList = visible.Select(f =>
        {
            double area = useGround ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters;
            double perim = useGround ? f.Metrics.GroundPerimeterMeters : f.Metrics.PlanarPerimeterMeters;
            double cLat = f.Points.Average(p => p.Latitude);
            double cLon = f.Points.Average(p => p.Longitude);
            return new
            {
                title = f.DisplayTitleWithDate,
                owner = f.EffectiveOwnerName,
                parcel = f.ParcelNumber,
                landUse = f.LandUse,
                group = f.GroupName,
                status = f.CaseStatus,
                color = string.IsNullOrWhiteSpace(f.ColorHex) ? "#38BDF8" : f.ColorHex,
                closed = f.IsClosedPolygon,
                area = Math.Round(area, 2),
                perim = Math.Round(perim, 2),
                cLat = Math.Round(cLat, 6),
                cLon = Math.Round(cLon, 6),
                coords = f.Points.Select(p => new[] { Math.Round(p.Latitude, 7), Math.Round(p.Longitude, 7) }).ToArray(),
                utm = f.Points.Select(p => new { lbl = p.Label, x = Math.Round(p.Easting, 3), y = Math.Round(p.Northing, 3) }).ToArray()
            };
        }).ToList();

        string jsonData = JsonSerializer.Serialize(dtoList);
        string safeTitle = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(projectTitle) ? "نقشه تعاملی نگارستان کَد" : projectTitle);
        string shamsi = PersianTextHelper.GetTodayShamsi(persianDigits);

        string html = $$"""
<!DOCTYPE html>
<html lang="fa" dir="rtl">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>{{safeTitle}}</title>
<link rel="stylesheet" href="https://unpkg.com/leaflet@1.9.4/dist/leaflet.css" />
<style>
  body { margin:0; font-family: Tahoma, Vazirmatn, sans-serif; background:#0f172a; color:#f8fafc; display:flex; flex-direction:column; height:100vh; }
  header { background:#1e293b; padding:10px 14px; border-bottom:1px solid #334155; display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:8px; }
  header h1 { margin:0; font-size:15px; color:#38bdf8; }
  header span { font-size:11px; color:#94a3b8; }
  .wrap { flex:1; display:flex; min-height:0; }
  #sidebar { width:280px; background:#111827; border-left:1px solid #334155; overflow-y:auto; padding:10px; box-sizing:border-box; }
  #map { flex:1; min-height:300px; }
  .card { background:#1e293b; border:1px solid #334155; border-radius:8px; padding:9px; margin-bottom:8px; cursor:pointer; transition:.15s; }
  .card:hover { border-color:#38bdf8; }
  .card b { display:block; font-size:12.5px; margin-bottom:4px; }
  .meta { font-size:11px; color:#cbd5e1; line-height:1.6; }
  .btn { display:inline-block; margin-top:6px; background:#0284c7; color:#fff; text-decoration:none; padding:4px 9px; border-radius:5px; font-size:11px; }
  #search { width:100%; box-sizing:border-box; padding:7px; margin-bottom:9px; border-radius:6px; border:1px solid #475569; background:#0f172a; color:#fff; font-family:inherit; }
  @media (max-width:768px) { .wrap { flex-direction:column-reverse; } #sidebar { width:100%; height:36vh; border-left:none; border-top:1px solid #334155; } }
</style>
</head>
<body>
<header>
  <h1>{{safeTitle}}</h1>
  <span>تاریخ تولید: {{shamsi}} | خروجی نگارستان کَد نسخه ۱.۷.۰</span>
</header>
<div class="wrap">
  <aside id="sidebar">
    <input id="search" type="text" placeholder="جستجوی مالک، پلاک یا تاریخ..." oninput="renderList(this.value)" />
    <div id="list"></div>
  </aside>
  <div id="map"></div>
</div>
<script src="https://unpkg.com/leaflet@1.9.4/dist/leaflet.js"></script>
<script>
const FEATURES = {{jsonData}};
let map, layers = [];
function initMap() {
  if (typeof L === 'undefined') {
    document.getElementById('map').innerHTML = '<div style="padding:24px;text-align:center;color:#94a3b8;">برای بارگذاری نقشه ماهواره‌ای اتصال اینترنت لازم است، اما اطلاعات پلاک‌ها در لیست قابل مشاهده است.</div>';
    renderList('');
    return;
  }
  map = L.map('map').setView([25.1358, 61.1886], 16);
  const sat = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}', { maxZoom: 20, attribution: 'Esri Imagery' }).addTo(map);
  const osm = L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: 'OSM' });
  L.control.layers({ 'تصویر ماهواره‌ای': sat, 'نقشه معابر': osm }).addTo(map);

  const group = L.featureGroup();
  FEATURES.forEach((f, idx) => {
    if (!f.coords || f.coords.length < 2) return;
    const layer = f.closed
      ? L.polygon(f.coords, { color: f.color, fillColor: f.color, fillOpacity: 0.28, weight: 2.5 })
      : L.polyline(f.coords, { color: f.color, weight: 3 });
    const gmap = `https://maps.google.com/?q=${f.cLat},${f.cLon}`;
    layer.bindPopup(`<div style="direction:rtl;font-family:Tahoma;font-size:12px;line-height:1.7;">
      <b>${f.title}</b><br/>
      مالک: ${f.owner || '—'}<br/>
      پلاک: ${f.parcel || '—'} | کاربری: ${f.landUse || '—'}<br/>
      مساحت: <b>${f.area.toLocaleString()} م²</b> | محیط: ${f.perim.toLocaleString()} متر<br/>
      <a href="${gmap}" target="_blank" style="color:#0284c7;">مسیریابی در گوگل‌مپ ↗</a>
    </div>`);
    layer.addTo(group);
    layers[idx] = layer;
  });
  group.addTo(map);
  if (group.getLayers().length > 0) map.fitBounds(group.getBounds().pad(0.18));
  renderList('');
}
function renderList(q) {
  const el = document.getElementById('list');
  const term = (q || '').trim().toLowerCase();
  el.innerHTML = '';
  FEATURES.forEach((f, idx) => {
    const hay = `${f.title} ${f.owner} ${f.parcel} ${f.group} ${f.landUse}`.toLowerCase();
    if (term && !hay.includes(term)) return;
    const gmap = `https://maps.google.com/?q=${f.cLat},${f.cLon}`;
    const card = document.createElement('div');
    card.className = 'card';
    card.innerHTML = `<b style="color:${f.color}">${f.title}</b>
      <div class="meta">مالک: ${f.owner || '—'} | پلاک: ${f.parcel || '—'}<br/>مساحت: ${f.area.toLocaleString()} م² | محیط: ${f.perim.toLocaleString()} م</div>
      <a class="btn" href="${gmap}" target="_blank" onclick="event.stopPropagation()">گوگل‌مپ</a>`;
    card.onclick = () => {
      if (map && layers[idx]) {
        map.fitBounds(layers[idx].getBounds().pad(0.3));
        layers[idx].openPopup();
      }
    };
    el.appendChild(card);
  });
}
window.onload = initMap;
</script>
</body>
</html>
""";
        File.WriteAllText(htmlPath, html, new UTF8Encoding(false));
    }
}
