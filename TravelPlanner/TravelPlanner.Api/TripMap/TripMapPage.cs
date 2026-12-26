using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TravelPlanner.Api.TripMap;

/// <summary>
/// GET /trip-map: the Google map the app shows inside its Trip map page. The page itself holds no trip data. The app puts
/// the stops after the # in the address, which browsers never send to a server, so it needs no sign-in.
/// </summary>
public static class TripMapPage
{
    public const string Path = "/trip-map";

    public static IServiceCollection AddTripMapPage(this IServiceCollection services)
    {
        services.AddOptions<GoogleMapsOptions>().BindConfiguration(GoogleMapsOptions.SectionName);
        return services;
    }

    public static void MapTripMapPage(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(Path, (HttpContext context, IOptionsSnapshot<GoogleMapsOptions> options, IHostEnvironment environment) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-cache";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            // Google checks the key's website restriction against the referrer.
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            return Results.Content(Render(options.Value.BrowserKey.Trim(), environment.IsDevelopment()), "text/html; charset=utf-8");
        }).ExcludeFromDescription();

    // Without a key, Development still loads Google's watermarked "for development purposes only" map.
    private static string Render(string key, bool allowWithoutKey) => Html
        .Replace("__KEY__", JsonSerializer.Serialize(key))
        .Replace("__ENABLED__", key.Length > 0 || allowWithoutKey ? "true" : "false");

    private const string Html = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Trip map</title>
        <style>
          html, body, #map { height: 100%; margin: 0; }
          body { background: #F4F5F8; color: #0F2454; font: 15px/1.4 "Segoe UI", Roboto, sans-serif; }
          #message { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center;
                     padding: 24px; text-align: center; background: #F4F5F8; z-index: 1; }
          #message[hidden] { display: none; }
          .stop { max-width: 230px; }
          .stop strong { display: block; font-size: 15px; }
          .stop span { display: block; margin: 2px 0 8px; color: #5E6282; }
          .stop a { color: #177A8F; font-weight: 600; }
        </style>
        </head>
        <body>
        <div id="message" role="status">Loading the map…</div>
        <div id="map"></div>
        <script>
        (() => {
          const key = __KEY__, enabled = __ENABLED__;
          const message = document.getElementById('message');
          let map, info, bounds, shapes = [], stops = [];

          const say = text => { message.textContent = text; message.hidden = !text; };

          // The app passes base64url JSON after the #. It is removed from the address straight away, before Google's
          // script loads, because that script reports the page's address to Google.
          function readStops() {
            const hash = location.hash.slice(1);
            if (!hash) return false;
            history.replaceState(null, '', location.pathname);
            try { stops = JSON.parse(atob(hash.replace(/-/g, '+').replace(/_/g, '/'))); }
            catch { stops = []; }
            return true;
          }

          function card(stop) {
            const box = document.createElement('div'), name = document.createElement('strong'),
                  detail = document.createElement('span'), link = document.createElement('a');
            box.className = 'stop';
            name.textContent = stop.name;
            detail.textContent = stop.detail;
            link.textContent = 'Open in Google Maps';
            if (/^https:\/\//i.test(stop.url)) link.href = stop.url;
            box.append(name, detail, link);
            return box;
          }

          function fit() {
            if (!map || !stops.length) return;
            map.fitBounds(bounds, 56);
            // One stop, or stops next to each other, would otherwise zoom in to a single building.
            google.maps.event.addListenerOnce(map, 'idle', () => { if (map.getZoom() > 16) map.setZoom(16); });
          }

          function draw() {
            if (!map) return;
            info.close();
            shapes.forEach(shape => shape.setMap(null));
            shapes = [];
            bounds = new google.maps.LatLngBounds();
            const routes = new Map();
            stops.forEach((stop, index) => {
              const position = { lat: stop.lat, lng: stop.lng };
              bounds.extend(position);
              if (!routes.has(stop.day)) routes.set(stop.day, { color: stop.color, path: [] });
              routes.get(stop.day).path.push(position);
              const marker = new google.maps.Marker({
                map, position, title: `Day ${stop.day}, stop ${stop.order}: ${stop.name}`, zIndex: stops.length - index,
                label: { text: String(stop.order), color: '#FFFFFF', fontSize: '13px', fontWeight: '700' },
                icon: {
                  path: 'M0,0 C-3,-8 -13,-13 -13,-23 A13,13 0 1 1 13,-23 C13,-13 3,-8 0,0 Z',
                  fillColor: stop.color, fillOpacity: 1, strokeColor: '#FFFFFF', strokeWeight: 2,
                  labelOrigin: new google.maps.Point(0, -23)
                }
              });
              marker.addListener('click', () => { info.setContent(card(stop)); info.open({ map, anchor: marker }); });
              shapes.push(marker);
            });
            routes.forEach(route => shapes.push(new google.maps.Polyline({
              map, path: route.path, strokeColor: route.color, strokeOpacity: 0.75, strokeWeight: 3
            })));
            fit();
          }

          window.initTripMap = () => {
            map = new google.maps.Map(document.getElementById('map'), {
              center: { lat: 20, lng: 0 }, zoom: 2, mapTypeControl: false, streetViewControl: false,
              fullscreenControl: false, zoomControl: true, cameraControl: false, gestureHandling: 'greedy', clickableIcons: false
            });
            info = new google.maps.InfoWindow();
            say('');
            draw();
          };
          // Google calls this when it rejects the key (wrong key, website restriction, billing).
          window.gm_authFailure = () => { if (key) say('Google Maps refused to load. Check the map key in the API settings.'); };

          readStops();
          addEventListener('hashchange', () => { if (readStops()) draw(); });

          if (!enabled) { say("The map isn't set up on the server yet."); return; }
          const script = document.createElement('script');
          script.src = 'https://maps.googleapis.com/maps/api/js?v=quarterly&loading=async&callback=initTripMap'
            + (key ? '&key=' + encodeURIComponent(key) : '');
          script.async = true;
          script.onerror = () => say("Google Maps couldn't be loaded. Check your connection and try again.");
          document.head.append(script);
        })();
        </script>
        </body>
        </html>
        """;
}
