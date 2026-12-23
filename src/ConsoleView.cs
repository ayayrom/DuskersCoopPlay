using System;
using UnityEngine;

namespace CoopPlay
{
    internal sealed class ConsoleView
    {
        static readonly Color Ink = new Color(0.025f, 0.055f, 0.065f);
        static readonly Color Dim = new Color(0.42f, 0.55f, 0.59f);
        static readonly Color Live = new Color(0.38f, 0.95f, 0.77f);
        static readonly Color Target = new Color(1f, 0.78f, 0.32f);
        GUIStyle label;
        int selected;

        public void Reset() => selected = 0;

        public void HandleInput(Session session)
        {
            var board = session.Latest;
            var rooms = board.Rooms;
            if (rooms.Length > 0)
            {
                int index = Math.Max(0, Array.FindIndex(rooms, r => r.Id == selected));
                if (Input.GetKeyDown(KeyCode.F5)) index = (index + rooms.Length - 1) % rooms.Length;
                if (Input.GetKeyDown(KeyCode.F6)) index = (index + 1) % rooms.Length;
                selected = rooms[index].Id;
                if (Input.GetKeyDown(KeyCode.F7)) session.Send(Order.Navigate, selected);
            }
            if (Input.GetKeyDown(KeyCode.F8)) session.Send(Order.Stop, 0);
            if (Input.GetKeyDown(KeyCode.F4))
                session.Send(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                    ? Order.GeneratorOff : Order.GeneratorOn, 0);
        }

        static void Fill(Rect box, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
        }

        void Text(Rect box, string text, Color color, int size = 15, bool centered = false)
        {
            GUI.color = Color.white;
            label.normal.textColor = color;
            label.fontSize = size;
            label.alignment = centered ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            GUI.Label(box, text, label);
        }

        public void Draw(Board board)
        {
            if (label == null) label = new GUIStyle(GUI.skin.label) {
                richText = false, wordWrap = false, clipping = TextClipping.Clip
            };
            var color = GUI.color;
            var matrix = GUI.matrix;
            var depth = GUI.depth;
            GUI.depth = -100;
            float scale = Mathf.Min(Screen.width / 960f, Screen.height / 540f);
            Fill(new Rect(0, 0, Screen.width, Screen.height), Ink);
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - 960 * scale) / 2, (Screen.height - 540 * scale) / 2),
                Quaternion.identity, new Vector3(scale, scale, 1));

            Text(new Rect(24, 10, 500, 38), "COOPPLAY    /    REMOTE OPERATOR", Live, 20);
            Text(new Rect(680, 12, 270, 32), board.Paused ? "HOST PAUSED" : "LINK ACTIVE", board.Paused ? Target : Live);
            Text(new Rect(845, 12, 115, 32), "[F10] Leave", Dim);
            Fill(new Rect(24, 52, 912, 1), Dim);
            DrawMap(board);

            Text(new Rect(680, 68, 260, 24), "FLEET    /    HP", Dim);
            int y = 100;
            int rowHeight = Math.Min(30, 175 / Math.Max(1, board.Drones.Length));
            foreach (var d in board.Drones)
            {
                Text(new Rect(680, y, 260, 28), string.Format("{0}   {1}    {2:0}/{3:0} {4}",
                    d.Number, d.Name, d.Health, d.MaxHealth, d.Assigned ? "   YOU" : ""), d.Assigned ? Live : Color.white);
                y += rowHeight;
            }
            Text(new Rect(680, 283, 260, 32), board.Activity, Live, 17);
            var room = Array.Find(board.Rooms, r => r.Id == selected);
            Text(new Rect(680, 322, 255, 34), room == null ? "No known rooms" :
                room.Label + (room.Powered ? "    /    POWERED" : "    /    OFFLINE"), Target, 18);
            Text(new Rect(680, 360, 260, 26), "[F5 / F6]   Previous / next room", Color.white);
            Text(new Rect(680, 388, 260, 26), "[F7]   Navigate      [F8]   Stop", Color.white);
            Text(new Rect(680, 416, 260, 26), "[F4]   Generator on", Color.white);
            Text(new Rect(680, 444, 260, 26), "[Shift + F4]   Generator off", Color.white);
            Fill(new Rect(24, 483, 912, 1), Dim);
            Text(new Rect(24, 490, 910, 36), ">   " + board.Status, Live, 17);
            GUI.matrix = matrix;
            GUI.color = color;
            GUI.depth = depth;
        }

        void DrawMap(Board board)
        {
            if (board.Rooms.Length == 0) return;
            float left = float.MaxValue, bottom = float.MaxValue, right = float.MinValue, top = float.MinValue;
            foreach (var r in board.Rooms)
            {
                left = Mathf.Min(left, r.X - r.Width / 2);
                right = Mathf.Max(right, r.X + r.Width / 2);
                bottom = Mathf.Min(bottom, r.Y - r.Height / 2);
                top = Mathf.Max(top, r.Y + r.Height / 2);
            }
            float zoom = Mathf.Min(590 / Mathf.Max(1, right - left), 360 / Mathf.Max(1, top - bottom));
            float x = 330 - (left + right) * zoom / 2, y = 265 + (top + bottom) * zoom / 2;
            foreach (var r in board.Rooms)
            {
                var box = new Rect(x + (r.X - r.Width / 2) * zoom, y - (r.Y + r.Height / 2) * zoom,
                    r.Width * zoom, r.Height * zoom);
                var edge = r.Id == selected ? Target : r.Powered ? Live : Dim;
                Fill(box, edge);
                if (box.width <= 4 || box.height <= 4) continue;
                Fill(new Rect(box.x + 2, box.y + 2, box.width - 4, box.height - 4), Ink);
                Text(box, r.Label, edge, 14);
            }
            foreach (var d in board.Drones)
            {
                var box = new Rect(x + d.X * zoom - 10, y - d.Y * zoom - 10, 20, 20);
                Fill(box, d.Assigned ? Live : Color.white);
                Text(box, d.Number.ToString(), Ink, 13, true);
            }
        }
    }
}
