using System;
using DuskersAPI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CoopPlay
{
    internal sealed class CrewHighlights
    {
        readonly ModContext mod;
        readonly RectTransform[] primary = new RectTransform[PilotTable.Slots];
        readonly RectTransform[] detail = new RectTransform[PilotTable.Slots];
        readonly ScreenMarker[] markers = new ScreenMarker[PilotTable.Slots];
        readonly int[] targets = new int[PilotTable.Slots];
        readonly CrewView[] views = new CrewView[PilotTable.Slots];
        Vector2 lastPointer;
        bool hovering;
        bool showing;
        float nextSelection;
        CrewView prior;

        internal CrewHighlights(ModContext mod) { this.mod = mod; }

        // The four independent segments occupy disjoint portions of the native
        // frame. They never replace its focus, damage, or selection colours.
        static void Stripe(ref RectTransform bar, Component target, int slot)
        {
            var parent = target == null ? null : target.transform as RectTransform;
            if (parent == null || !parent.gameObject.activeInHierarchy)
            {
                if (bar != null && bar.gameObject.activeSelf) bar.gameObject.SetActive(false);
                return;
            }
            if (bar == null)
            {
                bar = CrewHud.Child(parent, "CrewSeat" + slot, 0, 0, 0, 0);
                bar.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                var ink = bar.gameObject.AddComponent<Image>();
                ink.raycastTarget = false;
                ink.color = CrewHud.Player(slot);
                bar.anchorMin = new Vector2(slot / (float)PilotTable.Slots, 0);
                bar.anchorMax = new Vector2((slot + 1f) / PilotTable.Slots, 0);
                bar.offsetMin = new Vector2(2, -1);
                bar.offsetMax = new Vector2(-2, 3);
            }
            else if (bar.parent != parent) bar.SetParent(parent, false);
            if (!bar.gameObject.activeSelf) bar.gameObject.SetActive(true);
        }

        CrewCursor Read(CrewView view)
        {
            // Keyboard focus immediately wins back the marker. A stationary
            // mouse must not hide the selection when a new screen opens.
            Vector2 pointer = Input.mousePosition;
            if (view != prior || Input.anyKeyDown || !Plugin.Focused || !Input.mousePresent) hovering = false;
            else if (pointer != lastPointer) hovering = true;
            lastPointer = pointer;
            prior = view;
            if (Dialogs.Visible) return default(CrewCursor);
            int id;
            switch (view)
            {
                case CrewView.System: id = Maps.SelectedShip?.InternalId ?? 0; break;
                case CrewView.Galaxy: id = Maps.SelectedSystem?.InternalId ?? 0; break;
                case CrewView.Universe: id = Maps.Universe?.selectedViewNode?.InternalID ?? 0; break;
                default: return FleetCursors.Read(view, hovering ? pointer : (Vector2?)null);
            }
            return id == 0 ? default(CrewCursor) : new CrewCursor(FocusKind.Map, id);
        }

        static object Location(CrewView view, int id)
        {
            if (view == CrewView.System)
            {
                var ships = Maps.SelectedShip?.Parent?.Dungeons;
                if (ships != null)
                    foreach (var ship in ships) if (ship.InternalId == id) return ship;
            }
            if (view == CrewView.Galaxy) return Array.Find(Maps.Systems, system => system.InternalId == id);
            if (view == CrewView.Universe) return Array.Find(Maps.Galaxies, galaxy => galaxy.InternalID == id);
            return null;
        }

        // The native schematic detaches this plane between 0.2 s updates.
        // Follow its actual pose so a pan or zoom still projects immediately.
        static readonly System.Reflection.FieldInfo plane = AccessTools.Field(typeof(Drone), "_imagePlaneSV");
        static readonly System.Reflection.ConstructorInfo screenMarker = AccessTools.Constructor(typeof(ScreenMarker),
            new[] { typeof(ModContext), typeof(Func<Vector2?>), typeof(string), typeof(Texture) });

        ScreenMarker PilotTag(DroneHandle drone, string name)
        {
            var icon = (GameObject)plane.GetValue(drone.Native);
            if (icon == null) return null;
            Func<Vector2?> project = () => icon != null && drone.IsCurrent && Schematic.Visible &&
                Views.Project(icon.transform.position, out var point) ? (Vector2?)point : null;
            return (ScreenMarker)screenMarker.Invoke(new object[] { mod, project, name, Texture2D.whiteTexture });
        }

        void Mark(int slot, CrewView view, int id, string name)
        {
            var marker = markers[slot];
            if (id != 0 && marker != null && marker.IsCurrent && views[slot] == view && targets[slot] == id &&
                (view != CrewView.Schematic || marker.Label.text == name)) return;
            marker?.Dispose();
            markers[slot] = null;
            if (id == 0) return;
            bool pilot = view == CrewView.Schematic;
            if (pilot)
            {
                var drone = World.FindDrone(id);
                if (drone == null || !drone.IsCurrent || drone.Native.IsDead) return;
                marker = PilotTag(drone, name);
                if (marker == null) return;
            }
            else
            {
                var location = Location(view, id);
                if (location == null) return;
                marker = Maps.Mark(mod, location, (slot + 1).ToString(), Texture2D.whiteTexture);
            }
            markers[slot] = marker;
            targets[slot] = id;
            views[slot] = view;
            var label = marker.Label;
            if (DialogUI.Instance != null) label.font = DialogUI.Instance.bodyLabel.label.font;
            label.color = Color.black;
            label.fontSize = 16;
            label.alignment = TextAnchor.MiddleCenter;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 10;
            label.resizeTextMaxSize = 16;
            label.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            label.rectTransform.anchoredPosition = Vector2.zero;
            var size = new Vector2(pilot ? Mathf.Clamp(label.preferredWidth + 10, 42, 160) : 17, 18);
            label.rectTransform.sizeDelta = marker.Icon.rectTransform.sizeDelta = size;
            marker.Icon.color = CrewHud.Player(slot);
            marker.Offset = new Vector2(pilot ? 0 : (slot - 1.5f) * 19, -28);
        }

        public void Render(Session game)
        {
            var view = game.Views[game.Slot];
            bool mission = game.Stage == Stage.Mission && World.IsLoaded && GlobalSettings.MissionStarted;
            bool campaign = !World.IsLoaded && (game.Stage == Stage.Map || game.Stage == Stage.Boarding);
            bool map = campaign && CrewNavigation.OnMap(game);
            bool schematic = mission && view == CrewView.Schematic && Schematic.Visible;
            bool selecting = campaign && !map || mission && view == CrewView.Swap;
            if (!map && !selecting && !schematic && !showing) return;
            // A UI list can rebuild its rows in place. Re-resolve at 30 Hz,
            // immediately on keyboard input or a view change, without retaining
            // references to native rows beyond their lifetime.
            float now = Time.realtimeSinceStartup;
            if (selecting && showing && view == prior && now < nextSelection && !Input.anyKeyDown) return;
            nextSelection = selecting ? now + 1f / 30 : 0;
            showing = map || selecting || schematic;
            game.Cursors[game.Slot] = campaign || mission && view == CrewView.Swap ? Read(view) : default(CrewCursor);
            for (int slot = 0; slot < game.Players.Length; slot++)
            {
                Component item = null, child = null;
                int id = 0;
                if (game.Players[slot] != null && !game.Reconnecting)
                {
                    var cursor = game.Cursors[slot];
                    if (schematic)
                    {
                        // The lease, not a camera choice or queued input, owns this marker.
                        for (int d = 1; d <= PilotTable.Drones; d++)
                            if (game.Pilots.Owner(d) == slot) { id = d; break; }
                        if (id != 0 && SchematicViewCanvas.Instance != null && SchematicViewCanvas.Instance.dronePanels != null)
                            foreach (var panel in SchematicViewCanvas.Instance.dronePanels)
                                if (panel != null && panel.ThisDrone != null && panel.ThisDrone.DroneNumber == id) item = panel;
                    }
                    else if (game.Views[slot] == view && cursor.Kind != FocusKind.None)
                    {
                        if (map && cursor.Kind == FocusKind.Map) id = cursor.Target;
                        else if (campaign || mission && view == CrewView.Swap)
                            item = FleetCursors.Resolve(view, cursor, out child);
                    }
                }
                Stripe(ref primary[slot], item, slot);
                Stripe(ref detail[slot], child, slot);
                Mark(slot, view, id, game.Players[slot]);
            }
        }

        internal void Clear()
        {
            for (int i = 0; i < markers.Length; i++)
            {
                markers[i]?.Dispose();
                if (primary[i] != null) UnityEngine.Object.Destroy(primary[i].gameObject);
                if (detail[i] != null) UnityEngine.Object.Destroy(detail[i].gameObject);
            }
        }
    }
}
