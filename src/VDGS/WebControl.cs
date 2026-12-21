using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace VDGS
{
    /// <summary>
    /// Small HTTP control surface so the mod can be driven from a browser instead of
    /// from in-game keys.
    ///
    /// Every keyboard binding tried so far collided with something: F7 saves the scene,
    /// the arrow keys drive the track editor, and the numpad does not exist on a laptop.
    /// On top of that the game has no place to draw a HUD, so an in-game workflow gives
    /// no feedback at all. Moving control out of the process solves all of it at once,
    /// and works from another machine on the LAN while Parsec shows the game.
    ///
    /// Splat data is NOT uploaded through here - captures run to hundreds of megabytes
    /// and belong next to the game already (tools/deploy.sh). This only lists what is
    /// on disk and records which capture belongs to which track.
    ///
    /// Requests are handled on a listener thread, but Unity objects may only be touched
    /// on the main thread, so actions are queued and drained from Update().
    /// </summary>
    internal class WebControl : IDisposable
    {
        internal const int kDefaultPort = 8777;

        private readonly HttpListener m_Listener = new HttpListener();
        private readonly Queue<Action> m_MainThreadWork = new Queue<Action>();
        private readonly object m_Lock = new object();
        private Thread m_Thread;
        private volatile bool m_Running;

        /// <summary>Supplied by the plugin; all of these run on the main thread.</summary>
        internal Func<object> StatusProvider;
        internal Action<string> LoadSplat;      // null/empty unloads everything
        internal Action<string[]> BindCurrent;  // binds the given splats to the live track
        internal Action<string> UnbindTrack;    // null clears the live track's binding
        internal Action<string, float?, float?, float?, float?> SetTransform;  // splat, scale, yOffset, x, z
        internal Action<string, bool> SetBackdrop;             // splat, on
        internal Action<string, bool> SetBlackout;             // splat, on
        internal Action DumpHierarchy;                         // the F10 dump, without the key
        internal Action<string, bool> SetCollision;            // splat, on
        internal Action<string, string> SetCollisionView;      // splat, off|solid|wire
        internal Action<string, string, float?, bool?> SetOrientation;  // splat, up, turn, mirror
        internal Action<string, float?, long?> SetLod;                  // splat, lodDetail, lodBudget
        internal Action<bool> SetFastColour;

        internal string Url { get; private set; }
        internal string UiRoot { get; set; }

        internal bool Start(int port, StringBuilder log)
        {
            try
            {
                // '+' would need an URL ACL / admin rights; localhost does not, and the
                // machine is reached over the LAN via port forwarding or a direct bind.
                Url = "http://*:" + port + "/";
                m_Listener.Prefixes.Add(Url);
                m_Listener.Start();
            }
            catch (Exception e)
            {
                log?.AppendLine("web control: wildcard bind failed (" + e.Message + "), trying localhost");
                try
                {
                    m_Listener.Prefixes.Clear();
                    Url = "http://localhost:" + port + "/";
                    m_Listener.Prefixes.Add(Url);
                    m_Listener.Start();
                }
                catch (Exception e2)
                {
                    log?.AppendLine("web control: failed to listen - " + e2.Message);
                    return false;
                }
            }

            m_Running = true;
            m_Thread = new Thread(Loop) { IsBackground = true, Name = "VDGS web" };
            m_Thread.Start();
            log?.AppendLine("web control listening on " + Url);
            return true;
        }

        private void Loop()
        {
            while (m_Running)
            {
                HttpListenerContext ctx;
                try { ctx = m_Listener.GetContext(); }
                catch { if (m_Running) continue; else break; }

                try { Handle(ctx); }
                catch (Exception e)
                {
                    try { Respond(ctx, 500, "{\"error\":" + JsonConvert.ToString(e.Message) + "}"); }
                    catch { }
                }
            }
        }


        private void Handle(HttpListenerContext ctx)
        {
            var path = ctx.Request.Url.AbsolutePath.TrimEnd('/');
            if (path.Length == 0) path = "/";

            // Require a JSON content type on writes. A cross-origin page cannot set one
            // without a preflight, and there is no CORS policy to satisfy, so this is
            // what stops any site the user happens to visit from driving this API.
            // Only status may be read with GET: an <img> tag can send one from anywhere.
            if (ctx.Request.HttpMethod != "POST" && path != "/api/status"
                && path.StartsWith("/api/", StringComparison.Ordinal))
            {
                Respond(ctx, 405, "{\"error\":\"POST only\"}");
                return;
            }
            if (ctx.Request.HttpMethod == "POST")
            {
                // The media type itself: "text/plain; x=application/json" needs no preflight.
                var ct = (ctx.Request.ContentType ?? "").Split(';')[0].Trim();
                if (!ct.Equals("application/json", StringComparison.OrdinalIgnoreCase))
                {
                    Respond(ctx, 415, "{\"error\":\"Content-Type must be application/json\"}");
                    return;
                }
            }

            switch (path)
            {
                case "/api/status":
                    Respond(ctx, 200, JsonConvert.SerializeObject(RunOnMain(StatusProvider), Formatting.Indented));
                    return;

                case "/api/load":
                {
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);
                    string splat = null;
                    req?.TryGetValue("splat", out splat);
                    QueueOnMain(() => LoadSplat?.Invoke(splat));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/unload":
                    QueueOnMain(() => LoadSplat?.Invoke(null));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;

                case "/api/bind":
                {
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(body);
                    List<string> splats = null;
                    req?.TryGetValue("splats", out splats);
                    var arr = splats != null ? splats.ToArray() : new string[0];
                    QueueOnMain(() => BindCurrent?.Invoke(arr));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/backdrop":
                {
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
                    string splat = null; bool on = false;
                    if (req != null)
                    {
                        if (req.TryGetValue("splat", out var sv) && sv != null) splat = sv.ToString();
                        if (req.TryGetValue("on", out var ov) && ov != null) on = Convert.ToBoolean(ov);
                    }
                    var bName = splat; var bOn = on;
                    QueueOnMain(() => SetBackdrop?.Invoke(bName, bOn));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/dump":
                {
                    // Same as F10, reachable without a key: VelociDrone binds F10 to its
                    // network overlay, and macOS eats the function row unless fn is held.
                    // POST only: the Content-Type gate above covers POST alone, and this
                    // writes a file.
                    if (ctx.Request.HttpMethod != "POST")
                    {
                        Respond(ctx, 405, "{\"error\":\"POST only\"}");
                        return;
                    }
                    ReadBody(ctx);
                    QueueOnMain(() => DumpHierarchy?.Invoke());
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/blackout":
                {
                    if (ctx.Request.HttpMethod != "POST")
                    {
                        Respond(ctx, 405, "{\"error\":\"POST only\"}");
                        return;
                    }
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
                    string splat = null; bool on = false;
                    if (req != null)
                    {
                        if (req.TryGetValue("splat", out var sv) && sv != null) splat = sv.ToString();
                        if (req.TryGetValue("on", out var ov) && ov != null) on = Convert.ToBoolean(ov);
                    }
                    var bName = splat; var bOn = on;
                    QueueOnMain(() => SetBlackout?.Invoke(bName, bOn));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/fastcolour":
                {
                    if (ctx.Request.HttpMethod != "POST")
                    {
                        Respond(ctx, 405, "{\"error\":\"POST only\"}");
                        return;
                    }
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(ReadBody(ctx));
                    bool on = req != null && req.TryGetValue("on", out var ov) && ov != null && Convert.ToBoolean(ov);
                    QueueOnMain(() => SetFastColour?.Invoke(on));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/collision":
                {
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
                    string splat = null; bool on = false;
                    if (req != null)
                    {
                        if (req.TryGetValue("splat", out var sv) && sv != null) splat = sv.ToString();
                        if (req.TryGetValue("on", out var ov) && ov != null) on = Convert.ToBoolean(ov);
                    }
                    var cName = splat; var cOn = on;
                    QueueOnMain(() => SetCollision?.Invoke(cName, cOn));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/collisionview":
                {
                    var body = ReadBody(ctx);
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
                    string splat = null, mode = null;
                    if (req != null)
                    {
                        if (req.TryGetValue("splat", out var sv) && sv != null) splat = sv.ToString();
                        if (req.TryGetValue("mode", out var mv) && mv != null) mode = mv.ToString();
                    }
                    var vName = splat; var vMode = mode;
                    QueueOnMain(() => SetCollisionView?.Invoke(vName, vMode));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/transform":
                {
                    var body = ReadBody(ctx);
                    // Nullable throughout so the UI can send only the field it changed; a
                    // missing value must leave the others alone rather than resetting them.
                    var req = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
                    string splat = null, up = null;
                    float? scale = null, y = null, x = null, z = null, turn = null, lodDetail = null;
                    long? lodBudget = null;
                    bool? mirror = null;
                    if (req != null)
                    {
                        if (req.TryGetValue("splat", out var sv) && sv != null) splat = sv.ToString();
                        if (req.TryGetValue("scale", out var cv) && cv != null) scale = Convert.ToSingle(cv);
                        if (req.TryGetValue("y", out var yv) && yv != null) y = Convert.ToSingle(yv);
                        if (req.TryGetValue("x", out var xv) && xv != null) x = Convert.ToSingle(xv);
                        if (req.TryGetValue("z", out var zv) && zv != null) z = Convert.ToSingle(zv);
                        if (req.TryGetValue("turn", out var tv) && tv != null) turn = Convert.ToSingle(tv);
                        if (req.TryGetValue("up", out var uv) && uv != null) up = uv.ToString();
                        if (req.TryGetValue("mirror", out var mv) && mv != null) mirror = Convert.ToBoolean(mv);
                        if (req.TryGetValue("lodDetail", out var ld) && ld != null) lodDetail = Convert.ToSingle(ld);
                        if (req.TryGetValue("lodBudget", out var lb) && lb != null) lodBudget = Convert.ToInt64(lb);
                    }

                    // Reject rather than store: Compose's own default arm stays quiet about
                    // a bad axis on purpose (identity is the safe answer for data already on
                    // disk), which means a typo arriving here would sail through, land in
                    // placement.json, and sit there until someone happens to read the file.
                    if (up != null && !SplatOrientation.IsUp(up))
                    {
                        Respond(ctx, 400, "{\"error\":\"up must be one of +x -x +y -y +z -z\"}");
                        return;
                    }

                    var sName = splat; var sScale = scale; var sY = y; var sX = x; var sZ = z;
                    var sUp = up; var sTurn = turn; var sMirror = mirror;
                    var sLodDetail = lodDetail; var sLodBudget = lodBudget;
                    QueueOnMain(() =>
                    {
                        // An orientation-only request (e.g. just `up`) must not also run
                        // SetTransform: that path does a no-op SavePlacementData plus a full
                        // backdrop teardown and rebuild (new GameObject, new Mesh, new
                        // Material) for a request that changed none of scale/y/x/z. A
                        // dragged slider turns that into a rebuild per drag event.
                        if (sScale.HasValue || sY.HasValue || sX.HasValue || sZ.HasValue)
                            SetTransform?.Invoke(sName, sScale, sY, sX, sZ);
                        if (sUp != null || sTurn.HasValue || sMirror.HasValue)
                            SetOrientation?.Invoke(sName, sUp, sTurn, sMirror);
                        if (sLodDetail.HasValue || sLodBudget.HasValue)
                            SetLod?.Invoke(sName, sLodDetail, sLodBudget);
                    });
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                case "/api/unbind":
                {
                    // No track given means "the one loaded right now"; a name lets the
                    // bindings list delete any entry, including tracks that are not open.
                    var body = ReadBody(ctx);
                    string track = null;
                    if (!string.IsNullOrEmpty(body))
                    {
                        var req = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);
                        req?.TryGetValue("track", out track);
                    }
                    var t = track;
                    QueueOnMain(() => UnbindTrack?.Invoke(t));
                    Respond(ctx, 200, "{\"ok\":true}");
                    return;
                }

                default:
                    if (path.StartsWith("/api/", StringComparison.Ordinal))
                    {
                        Respond(ctx, 404, "{\"error\":\"not found\"}");
                        return;
                    }
                    ServeUi(ctx, path);
                    return;
            }
        }

        private void ServeUi(HttpListenerContext ctx, string urlPath)
        {
            var result = VdgsPaths.ResolveUi(UiRoot, urlPath, out var filePath);
            if (result == VdgsPaths.UiResult.MissingUi)
            {
                Respond(ctx, 200, WebUi.Html, "text/html; charset=utf-8");
                return;
            }
            if (result == VdgsPaths.UiResult.Forbidden || result == VdgsPaths.UiResult.NotFound
                || filePath == null)
            {
                Respond(ctx, 404, "{\"error\":\"not found\"}");
                return;
            }

            var bytes = File.ReadAllBytes(filePath);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = VdgsPaths.MimeType(filePath);
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.Headers["Cache-Control"] = VdgsPaths.CacheControl(urlPath);
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }

        private static string ReadBody(HttpListenerContext ctx)
        {
            using (var r = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8))
                return r.ReadToEnd();
        }

        private static void Respond(HttpListenerContext ctx, int status, string body,
                                    string contentType = "application/json; charset=utf-8")
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = bytes.Length;
            // No Access-Control-Allow-Origin on purpose. The UI is served from this same
            // server, so it needs none, and adding one would let any page the user visits
            // drive the control API on their machine.
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }

        private void QueueOnMain(Action a)
        {
            lock (m_Lock) m_MainThreadWork.Enqueue(a);
        }

        /// <summary>
        /// Runs a producer on the main thread and waits for it. Status has to be read
        /// from live Unity objects, which is illegal off the main thread.
        /// </summary>
        private object RunOnMain(Func<object> f)
        {
            if (f == null) return null;

            object result = null;
            var done = new ManualResetEventSlim(false);
            QueueOnMain(() =>
            {
                try { result = f(); }
                finally { done.Set(); }
            });

            // If the game is paused or shutting down the pump may never run; do not hang.
            if (!done.Wait(TimeSpan.FromSeconds(5)))
                return new Dictionary<string, object> { { "error", "main thread did not respond" } };
            return result;
        }

        /// <summary>Call once per frame from the plugin's Update.</summary>
        internal void Pump()
        {
            while (true)
            {
                Action a;
                lock (m_Lock)
                {
                    if (m_MainThreadWork.Count == 0) return;
                    a = m_MainThreadWork.Dequeue();
                }
                try { a(); }
                catch (Exception e) { VdgsPlugin.Log.LogError("web action failed: " + e); }
            }
        }

        public void Dispose()
        {
            m_Running = false;
            try { m_Listener.Stop(); } catch { }
            try { m_Listener.Close(); } catch { }
        }
    }
}
