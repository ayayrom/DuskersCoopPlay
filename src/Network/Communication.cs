using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CoopPlay
{
    internal sealed partial class Session
    {
        public Compatibility Manifest { get; set; } = new Compatibility();
        public bool Open { get; private set; } = true;
        readonly HashSet<string> removed = new HashSet<string>();
        readonly Queue<string> chat = new Queue<string>();
        public string[] Chat => chat.ToArray();
        public event Action<string> ChatReceived;
        int chatId, inheritedChat;
        bool replaceHistory;
        string sending;
        float nextChat, clock, echo;

        public bool SetOpen(bool value)
        {
            if (!Hosting) return false;
            Open = value;
            nextWrite = 0;
            return true;
        }

        internal string Reservation(int slot) => Hosting && slot >= 0 && slot < states.Length ? states[slot]?.Name : null;

        public bool Remove(int slot)
        {
            if (Reservation(slot) == null || slot == HostSlot) return false;
            var identity = states[slot].Identity;
            if (identity != null)
            {
                if (removed.Count >= 1024) return false;
                removed.Add(identity);
            }
            var peer = peers.Find(p => p.Name != null && p.Slot == slot);
            if (peer != null)
            {
                if (!peer.Busy)
                {
                    peer.Write(Packet.Rejected, w => w.Display("Removed from this session."));
                    try { peer.Flush(); } catch (Exception error) when (SocketFailure(error)) { }
                }
                Drop(peer, clock);
            }
            states[slot] = null;
            expected &= ~(1 << slot);
            nextWrite = 0;
            return true;
        }

        static bool ValidChat(string message)
        {
            if (string.IsNullOrEmpty(message) || message.Trim().Length == 0 || message.Length > 160 ||
                Encoding.UTF8.GetByteCount(message) > 240) return false;
            foreach (char c in message)
                if (char.IsControl(c) || c == '<' || c == '>' || char.IsSurrogate(c)) return false;
            return true;
        }

        public bool Say(string text)
        {
            if (!Connected || Reconnecting || clock < nextChat || sending != null || !ValidChat(text)) return false;
            nextChat = clock + 0.75f;
            if (Hosting) RecordChat(++chatId, player + " > " + text.Trim());
            else sending = text.Trim();
            nextWrite = 0;
            return true;
        }

        void AcceptChat(Peer peer, string message)
        {
            var state = states[peer.Slot];
            if (!ValidChat(message) || state.NextChat > clock) return;
            state.NextChat = clock + 0.65f;
            RecordChat(++chatId, peer.Name + " > " + message.Trim());
            nextWrite = 0;
        }

        void RecordChat(int id, string line)
        {
            chatId = id;
            if (chat.Count == 64) chat.Dequeue();
            chat.Enqueue(line);
            ChatReceived?.Invoke(line);
        }

        void WriteChat(Peer peer, BinaryWriter writer)
        {
            writer.Write(Open);
            writer.Write(clock);
            writer.Write(inheritedChat);
            int first = chatId - chat.Count + 1;
            int from = Math.Max(first, peer.ChatId + 1);
            writer.Write((byte)Math.Max(0, chatId - from + 1));
            if (from > chatId) return;
            writer.Write(from);
            foreach (var line in chat) if (first++ >= from) writer.Display(line);
            peer.ChatId = chatId;
        }

        void ReadChat(BinaryReader reader)
        {
            Open = reader.ReadBoolean();
            echo = reader.Real(0, float.MaxValue);
            int inherited = reader.Range(0);
            // The new owner may have missed the previous owner's last lines.
            // Replace the history once, without replaying old notifications or
            // suppressing a new message that reuses a discarded sequence number.
            int seen = 0;
            if (replaceHistory)
            {
                replaceHistory = false;
                seen = Math.Min(chatId, inherited);
                chat.Clear();
                chatId = 0;
            }
            int count = reader.ReadByte();
            if (count > 64) throw new InvalidDataException("Invalid chat history.");
            if (count == 0) return;
            int first = reader.Range(1, int.MaxValue - count);
            for (int i = 0; i < count; i++)
            {
                string line = reader.Display();
                if (line.Length > 183 || line.IndexOfAny(new[] { '<', '\n', '\r' }) >= 0)
                    throw new InvalidDataException("Invalid chat line.");
                if (first + i <= seen)
                {
                    chat.Enqueue(line);
                    chatId = first + i;
                }
                else if (first + i > chatId) RecordChat(first + i, line);
            }
        }
    }
}
