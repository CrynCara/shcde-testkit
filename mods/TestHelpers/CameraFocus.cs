// Moves the in-game camera so that a game tile is in the middle of the screen, with a feedback loop.
//
// Setting the camera position once is not enough: terrain height, zoom and the game's own camera limits make the
// tile in the screen centre differ from the target. CentreOn therefore
//   1. sets the camera the way the game does (tile -> world position including terrain height),
//   2. measures which tile is really in the screen centre and corrects by the world distance to the target,
//   3. stops with Ok once the centre tile is at most TileTolerance tiles from the target and the camera stood
//      still for half a second.
// Near the map edge the game limits the camera: the requested position is not reached and two attempts end at
// the same place. Then CentreOn stops with Clamped; whether the target is still fully visible is up to the
// caller (for example with ScreenPoint).
//
// The player's own camera movement (edge scrolling: the mouse may rest at a window edge while the game runs in the
// background) would move the camera away again. CentreOn therefore sets CameraControls2D.AllowMove = false and
// leaves it so, so that a screenshot right afterwards still shows the target. Call ReleaseCamera() to give the
// camera back to the player.
//
// Unity thread only, inside an Automation step of a running mission.
using System;
using System.Collections.Generic;
using System.Globalization;
using APIShared.Automation;

namespace Testkit.Harness
{
    public sealed class CameraResult
    {
        /// <summary>The centre tile is close enough to the target and the camera stands still.</summary>
        public bool Ok { get; internal set; }
        /// <summary>The game limits the camera (map edge): it rests at its limit, the target is not centred.</summary>
        public bool Clamped { get; internal set; }
        public float CameraX { get; internal set; } = float.NaN;
        public float CameraY { get; internal set; } = float.NaN;
        /// <summary>Attempts and final position, for a log line.</summary>
        public string Text { get; internal set; } = "-";
    }

    public static class CameraFocus
    {
        public const int TileTolerance = 2;
        public const int MaxAttempts = 8;
        private const float ClampTolerance = 0.25f;  // world distance requested -> actual above which the camera counts as limited
        private const float RestTolerance = 0.5f;    // two limited attempts closer than this count as "the same place"
        private const float StillTolerance = 0.05f;
        private static bool? _allowMoveBefore;

        /// <summary>Centres the camera on game tile (x, y). See the file header for the meaning of the result.</summary>
        public static IEnumerable<AutomationWait> CentreOn(int x, int y, CameraResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            var log = new List<string>();
            float lastX = float.NaN, lastY = float.NaN;
            LockCamera();
            yield return AutomationWait.NextFrame;
            yield return AutomationWait.NextFrame;

            for (int attempt = 0; attempt < MaxAttempts && !result.Ok && !result.Clamped; attempt++)
            {
                var controls = CameraControls2D.instance;
                if (GameMap.instance == null || controls == null) { result.Text = "no GameMap or CameraControls2D"; yield break; }
                if (!World(x, y, out UnityEngine.Vector3 target)) { result.Text = "tile " + x + "," + y + " is not on the map"; yield break; }

                float requestX, requestY;
                if (attempt > 0 && CentreTile(out int cx, out int cy) && World(cx, cy, out UnityEngine.Vector3 now))
                {
                    requestX = controls.getCameraXPos() + (target.x - now.x);
                    requestY = controls.getCameraYPos() + (target.y - now.y);
                    log.Add("correct(" + cx + "," + cy + ")");
                }
                else
                {
                    requestX = target.x + 0.5f;
                    requestY = target.y - 0.5f;
                    log.Add("set");
                }
                SetCamera(requestX, requestY);
                for (int f = 0; f < 6; f++) yield return AutomationWait.NextFrame;
                yield return AutomationWait.Delay(TimeSpan.FromSeconds(0.3));

                float camX = CameraControls2D.instance.getCameraXPos(), camY = CameraControls2D.instance.getCameraYPos();
                bool limited = Math.Abs(camX - requestX) > ClampTolerance || Math.Abs(camY - requestY) > ClampTolerance;
                bool sameAsLast = !float.IsNaN(lastX) && Math.Abs(camX - lastX) < RestTolerance && Math.Abs(camY - lastY) < RestTolerance;
                lastX = camX;
                lastY = camY;
                if (!CentreTile(out int centreX, out int centreY)) { log.Add("centre?"); continue; }
                int error = Math.Max(Math.Abs(centreX - x), Math.Abs(centreY - y));
                log.Add("centre=" + centreX + "," + centreY + " err=" + error + (limited ? " limited" : ""));

                yield return AutomationWait.Delay(TimeSpan.FromSeconds(0.5));
                if (!IsStillAt(camX, camY)) { log.Add("moved"); continue; }
                if (error > TileTolerance)
                {
                    if (!limited || !sameAsLast) continue;
                    result.Clamped = true;
                }
                else
                {
                    if (!CentreTile(out int againX, out int againY) || Math.Max(Math.Abs(againX - x), Math.Abs(againY - y)) > TileTolerance)
                    { log.Add("moved"); continue; }
                    result.Ok = true;
                }
                result.CameraX = camX;
                result.CameraY = camY;
            }

            var cc = CameraControls2D.instance;
            result.Text = "ok=" + result.Ok + " clamped=" + result.Clamped + " attempts=" + string.Join(">", log) +
                          (cc == null ? "" : " cam=" + cc.getCameraXPos().ToString("0.00", CultureInfo.InvariantCulture) + "," +
                                             cc.getCameraYPos().ToString("0.00", CultureInfo.InvariantCulture));
        }

        /// <summary>Stops the player's camera movement (edge scrolling, keys); CentreOn calls it.</summary>
        public static void LockCamera()
        {
            var controls = CameraControls2D.instance;
            if (controls == null) return;
            if (!_allowMoveBefore.HasValue) _allowMoveBefore = controls.AllowMove;
            controls.AllowMove = false;
        }

        /// <summary>Gives the camera back to the player (restores AllowMove as it was before the first lock).</summary>
        public static void ReleaseCamera()
        {
            var controls = CameraControls2D.instance;
            if (controls != null && _allowMoveBefore.HasValue) controls.AllowMove = _allowMoveBefore.Value;
            _allowMoveBefore = null;
        }

        /// <summary>Game tile in the middle of the screen, or false if there is none (for example off the map).</summary>
        public static bool CentreTile(out int x, out int y)
        {
            x = y = -1;
            try
            {
                var map = GameMap.instance;
                if (map == null) return false;
                var world = UnityEngine.Vector3.zero;
                var cell = UnityEngine.Vector3Int.zero;
                int depth = 0;
                var screenCentre = new UnityEngine.Vector3(UnityEngine.Screen.width / 2f, UnityEngine.Screen.height / 2f, 0f);
                map.CalcMapTileFromMousePos(screenCentre, ref world, ref cell, ref depth, true, true);
                GameMapTile tile = map.getMapTile(cell.x, cell.y);
                if (tile == null) return false;
                x = tile.gameMapX;
                y = tile.gameMapY;
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Game tile in the middle of the current map, read from the game's tilemap. Use this instead of half the map
        /// size: game tile coordinates are not 0..size (the game maps them into a larger coordinate space).
        /// </summary>
        public static bool MapCentreTile(out int x, out int y)
        {
            x = y = -1;
            try
            {
                var map = GameMap.instance;
                if (map == null) return false;
                int half = map.getMapTileSize(); // half the tilemap edge
                GameMapTile tile = map.getMapTile(half, half);
                if (tile == null) return false;
                x = tile.gameMapX;
                y = tile.gameMapY;
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>World position of a game tile as the game computes it (including terrain height).</summary>
        public static bool World(int gameX, int gameY, out UnityEngine.Vector3 position)
        {
            position = UnityEngine.Vector3.zero;
            var map = GameMap.instance;
            if (map == null) return false;
            map.mapGameTileToTilemapCoord(gameX, gameY, out int tileX, out int tileY);
            GameMapTile tile = map.getMapTile(tileX, tileY);
            if (tile == null) return false;
            position = map.getSpritePosVector(tileX, tileY);
            if (!EngineInterface.FlattenedLandscape) position.y += tile.height;
            return true;
        }

        /// <summary>Screen position (origin top left, pixels) of a game tile's centre, through the Unity camera.</summary>
        public static bool ScreenPoint(int gameX, int gameY, out float screenX, out float screenY)
        {
            screenX = screenY = float.NaN;
            var camera = UnityEngine.Camera.main;
            if (camera == null || !World(gameX, gameY, out UnityEngine.Vector3 world)) return false;
            UnityEngine.Vector3 screen = camera.WorldToScreenPoint(world);
            screenX = screen.x;
            screenY = UnityEngine.Screen.height - screen.y;
            return true;
        }

        /// <summary>True if the camera is still at (x, y).</summary>
        public static bool IsStillAt(float x, float y)
        {
            var controls = CameraControls2D.instance;
            return controls != null && !float.IsNaN(x) &&
                   Math.Abs(controls.getCameraXPos() - x) < StillTolerance && Math.Abs(controls.getCameraYPos() - y) < StillTolerance;
        }

        private static void SetCamera(float x, float y)
        {
            CameraControls2D.instance.setCameraPos(x, y);
            GameMap.instance.PreCalcScreenCentre();
            GameMap.instance.ignoreNextCachedBounds = false;
        }
    }
}
