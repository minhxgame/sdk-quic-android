using UnityEngine;
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections;

[System.Serializable]
public class RoomInfo
{
    public string roomId;
    public string roomName;
    public int playerCount;
}

[System.Serializable]
public class PlayerState
{
    public string playerId;
    public float x, y, z;
    public string name;
}

public class GameClientSDK : MonoBehaviour
{
    public static GameClientSDK Instance { get; private set; }

    [Header("Server Config")]
    public string serverIp = "103.214.9.138";
    public int serverPort = 4443;
    public string alpnProtocol = "hq-interop";

    private const ushort SEND_MAGIC = 0xABCD;
    private const ushort RECV_MAGIC = 0xAFDC;
    private const int HEADER_SIZE = 14;

    // Groups
    private const int AUTH_GROUP_ID = 1;
    private const int LOBBY_GROUP_ID = 2;
    private const int MOVE_GROUP_ID = 3;
    private const int SERVER_GROUP_ID = 255;

    // Actions
    private const int REGISTER_ACTION_ID = 1;
    private const int CONNECT_ACTION_ID = 2;
    private const int DISCONNECT_ACTION_ID = 3;
    private const int JOIN_MAP_ACTION_ID = 1;
    private const int CREATE_MAP_ACTION_ID = 2;
    private const int LEAVE_MAP_ACTION_ID = 3;
    private const int GET_ROOM_LIST_ACTION_ID = 4;
    private const int AUTO_JOIN_ACTION_ID = 5;
    private const int MOVE_ACTION_ID = 1;
    private const int PING_ACTION_ID = 0;
    private const int SERVER_ACTION_ID = 255;

    // Events
    public event Action OnConnected;
    public event Action<long> OnPingResult;
    public event Action<List<RoomInfo>> OnRoomListReceived;
    public event Action OnJoinSuccess;
    public event Action OnCreateSuccess;
    public event Action<string> OnConnectFailed;
    public event Action<byte, string, string> OnRegisterResult;
    public event Action OnConnectSuccess;
    public event Action<PlayerState, List<PlayerState>> OnGameStateReceived;

    // Native
    private const string DLL_NAME = "UnityQuicBridge";
    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Native_Connect(string ip, int port, string alpn);
    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Native_Send(byte[] data, int length);
    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Native_GetMessage(byte[] outBuffer, int maxLen);
    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Native_Cleanup();

    private byte[] _tempBuffer = new byte[4096];
    private List<byte> _streamBuffer = new List<byte>();
    private bool _isConnecting = false;
    private bool _isSafeToCallNative = true;
    private Coroutine _keepAliveCoroutine;

    private void Awake() { if (Instance == null) { Instance = this; DontDestroyOnLoad(gameObject); } else Destroy(gameObject); _isSafeToCallNative = true; }

    private void Update()
    {
        if (!_isSafeToCallNative) return;
        for (int i = 0; i < 10; i++)
        {
            int len = Native_GetMessage(_tempBuffer, _tempBuffer.Length);
            if (len > 0)
            {
                if (len < 50)
                {
                    string textData = Encoding.ASCII.GetString(_tempBuffer, 0, len);
                    if (textData == "[SYS]CONNECTED")
                    {
                        Debug.Log("<color=green>✅ Connected!</color>"); OnConnected?.Invoke();
                        continue;
                    }
                    else if (textData.StartsWith("[SYS]ERROR") || textData == "[SYS]DISCONNECTED") { Debug.LogWarning(textData); continue; }
                }
                for (int k = 0; k < len; k++) _streamBuffer.Add(_tempBuffer[k]);
                ProcessStream();
            }
            else break;
        }
    }

    // --- CORE SEND ---
    private void SendPacket(int groupId, int actionId, int payloadLen, byte[] payload = null)
    {
        if (!_isSafeToCallNative) return;
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            w.Write((ushort)SEND_MAGIC);
            w.Write((int)groupId);
            w.Write((int)actionId);
            w.Write((int)payloadLen);
            if (payload != null && payloadLen > 0) w.Write(payload);

            byte[] finalPacket = ms.ToArray();
            if (groupId == MOVE_GROUP_ID && actionId == MOVE_ACTION_ID)
            {
                string hex = BitConverter.ToString(finalPacket);
            }
            Native_Send(finalPacket, finalPacket.Length);
        }
    }

    private byte[] CreateTextPayload(string text)
    {
        byte[] buffer = new byte[16];
        if (!string.IsNullOrEmpty(text))
        {
            byte[] textBytes = Encoding.UTF8.GetBytes(text);
            Array.Copy(textBytes, 0, buffer, 0, Mathf.Min(textBytes.Length, 16));
        }
        return buffer;
    }
    private string Raw16ToString(byte[] buffer)
    {
        if (buffer == null || buffer.Length == 0) return "";
        int count = 0;
        while (count < buffer.Length && buffer[count] != 0) count++;
        return Encoding.UTF8.GetString(buffer, 0, count);
    }

    private string Raw16ToUUID(byte[] buffer)
    {
        if (buffer == null || buffer.Length != 16) return "";
        return new Guid(buffer).ToString();
    }

    private byte[] UUIDToRaw16(string uuidString)
    {
        try
        {
            return Guid.Parse(uuidString).ToByteArray();
        }
        catch
        {
            Debug.LogError("Lỗi convert UUID: " + uuidString);
            return new byte[16];
        }
    }

    public void SendRegister(string username)
    {
        SendPacket(AUTH_GROUP_ID, REGISTER_ACTION_ID, 16, CreateTextPayload(username));
    }

    public void SendConnect(string playerId)
    {
        // UUID String -> 16 Bytes
        byte[] payload = UUIDToRaw16(playerId);
        SendPacket(AUTH_GROUP_ID, CONNECT_ACTION_ID, 16, payload);
    }

    public void SendDisconnect()
    {
        SendPacket(AUTH_GROUP_ID, DISCONNECT_ACTION_ID, 0, null);
    }

    public void SendJoinMap(string roomId)
    {
        byte[] payload = UUIDToRaw16(roomId);
        SendPacket(LOBBY_GROUP_ID, JOIN_MAP_ACTION_ID, 16, payload);
    }

    public void SendCreateMap(string roomName)
    {
        SendPacket(LOBBY_GROUP_ID, CREATE_MAP_ACTION_ID, 16, CreateTextPayload(roomName));
    }

    public void SendLeaveMap()
    {
        SendPacket(LOBBY_GROUP_ID, LEAVE_MAP_ACTION_ID, 0, null);
    }

    public void SendGetRoomList()
    {
        SendPacket(LOBBY_GROUP_ID, GET_ROOM_LIST_ACTION_ID, 0, null);
    }

    public void SendAutoJoin()
    {
        SendPacket(LOBBY_GROUP_ID, AUTO_JOIN_ACTION_ID, 0, null);
    }

    public void SendMove(float x, float y, float z, int state, long ticks)
    {
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            float sendX = x + 10f;
            float sendY = y;
            float sendZ = z + 10f;

            w.Write(sendX);
            w.Write(sendY);
            w.Write(sendZ);
            w.Write(state);
            w.Write(ticks);

            byte[] payload = ms.ToArray();

            // Debug giá trị thực tế gửi đi
            string hex = BitConverter.ToString(payload);

            SendPacket(MOVE_GROUP_ID, MOVE_ACTION_ID, payload.Length, payload);
        }
    }

    public void SendPing()
    {
        SendPacket(SERVER_GROUP_ID, PING_ACTION_ID, 8, BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    // --- PARSER ---
    private void ProcessStream()
    {
        while (_streamBuffer.Count >= HEADER_SIZE)
        {
            byte[] raw = _streamBuffer.ToArray();
            ushort magic = BitConverter.ToUInt16(raw, 0);
            if (magic != RECV_MAGIC)
            {
                _streamBuffer.RemoveAt(0);
                continue;
            }
            int groupId = BitConverter.ToInt32(raw, 2);
            int actionId = BitConverter.ToInt32(raw, 6);
            int payloadLen = BitConverter.ToInt32(raw, 10);

            int totalSize = HEADER_SIZE + payloadLen;
            if (_streamBuffer.Count < totalSize) return;

            byte[] payload = _streamBuffer.GetRange(HEADER_SIZE, payloadLen).ToArray();
            _streamBuffer.RemoveRange(0, totalSize);
            HandlePacket(groupId, actionId, payload);
        }
    }

    private void HandlePacket(int group, int action, byte[] payload)
    {
        if (group == SERVER_GROUP_ID)
        {
            if (action == PING_ACTION_ID && payload.Length >= 8)
            {
                long rtt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - BitConverter.ToInt64(payload, 0);
                OnPingResult?.Invoke(rtt);
            }
            else if (action == SERVER_ACTION_ID)
            {
                using (MemoryStream ms = new MemoryStream(payload))
                using (BinaryReader r = new BinaryReader(ms)) ParseServerTickrateResponse(r);
            }
        }
        else if (group == AUTH_GROUP_ID)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms))
            {
                if (action == REGISTER_ACTION_ID) ParseRegisterResponse(r);
                else if (action == CONNECT_ACTION_ID)
                {
                    byte status = r.ReadByte();
                    if (status == 1)
                    {
                        OnConnectSuccess?.Invoke();
                        Debug.Log("<color=green>✅ [Auth] Kết nối thành công!</color>");
                    }
                    else
                    {
                        long remain = ms.Length - ms.Position;
                        string msg = (remain > 0) ? Encoding.UTF8.GetString(r.ReadBytes((int)remain)) : "Unknown Error";
                        Debug.LogWarning($"⚠️ [Auth] Lỗi kết nối: {msg}");
                        UnityMainThreadDispatcher.Instance().Enqueue(() => OnConnectFailed?.Invoke(msg));
                    }
                }
            }
        }
        else if (group == LOBBY_GROUP_ID)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms))
            {
                if (action == GET_ROOM_LIST_ACTION_ID) ParseRoomList(r);
                else if (action == JOIN_MAP_ACTION_ID) UnityMainThreadDispatcher.Instance().Enqueue(() => OnJoinSuccess?.Invoke());
                else if (action == CREATE_MAP_ACTION_ID) UnityMainThreadDispatcher.Instance().Enqueue(() => OnCreateSuccess?.Invoke());
            }
        }
        else if (group == MOVE_GROUP_ID)
        {
            if (payload.Length > 1)
            {
                string errorMsg = Encoding.UTF8.GetString(payload, 1, payload.Length - 1);
                Debug.LogError($"[Move Error] {errorMsg}");
            }
        }
    }

    // --- PARSE FUNCTIONS ---
    private void ParseRegisterResponse(BinaryReader r)
    {
        try
        {
            byte status = r.ReadByte();
            string pid = Raw16ToUUID(r.ReadBytes(16));
            string name = Raw16ToString(r.ReadBytes(16));

            Debug.Log($"[Register] Stat:{status} ID:{pid} Name:{name}");
            UnityMainThreadDispatcher.Instance().Enqueue(() => OnRegisterResult?.Invoke(status, pid, name));
        }
        catch (Exception e) { Debug.LogError("Parse Register Err: " + e.Message); }
    }

    private void ParseRoomList(BinaryReader r)
    {
        try
        {
            byte status = r.ReadByte();
            if (status != 1) return;

            List<RoomInfo> rooms = new List<RoomInfo>();
            byte count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                RoomInfo info = new RoomInfo();
                info.roomId = Raw16ToUUID(r.ReadBytes(16));
                info.roomName = Raw16ToString(r.ReadBytes(16));
                info.playerCount = r.ReadByte();
                rooms.Add(info);
            }
            UnityMainThreadDispatcher.Instance().Enqueue(() => OnRoomListReceived?.Invoke(rooms));
        }
        catch (Exception e) { Debug.LogError("Parse Room Err: " + e.Message); }
    }

    private void ParseServerTickrateResponse(BinaryReader r)
    {
        try
        {
            long startPos = r.BaseStream.Position;
            byte[] rawBytes = r.ReadBytes((int)(r.BaseStream.Length - startPos));
            string hexDump = BitConverter.ToString(rawBytes);
            r.BaseStream.Position = startPos;
            long len = r.BaseStream.Length;
            if (len < 1) return;
            byte status = r.ReadByte();
            if (status != 1) return;

            if (r.BaseStream.Position + 44 > len) return;
            PlayerState localP = ReadNextPlayerState(r);

            if (r.BaseStream.Position >= len)
            {
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                    OnGameStateReceived?.Invoke(localP, new List<PlayerState>()));
                return;
            }

            if (r.BaseStream.Position + 4 > len) return;
            int remoteCount = r.ReadInt32();

            // 5. Đọc danh sách Remote
            List<PlayerState> remoteList = new List<PlayerState>();
            for (int i = 0; i < remoteCount; i++)
            {
                if (r.BaseStream.Position + 44 > len) break;
                remoteList.Add(ReadNextPlayerState(r));
            }

            UnityMainThreadDispatcher.Instance().Enqueue(() =>
                OnGameStateReceived?.Invoke(localP, remoteList));
        }
        catch (Exception e)
        {
            Debug.LogError($"Parse Tickrate Err: {e.Message}");
        }
    }

    private PlayerState ReadNextPlayerState(BinaryReader r)
    {
        PlayerState p = new PlayerState();
        p.playerId = Raw16ToUUID(r.ReadBytes(16));
        float serverX = r.ReadSingle();
        float serverY = r.ReadSingle();
        float serverZ = r.ReadSingle();

        p.x = serverX - 10f;
        p.y = serverY;
        p.z = serverZ - 10f;

        p.name = Raw16ToString(r.ReadBytes(16));
        return p;
    }

    public void Connect() { _isSafeToCallNative = true; if (!_isConnecting) Native_Connect(serverIp, serverPort, alpnProtocol); _isConnecting = true; }
    public void Disconnect() { if (_isConnecting) { if (_keepAliveCoroutine != null) StopCoroutine(_keepAliveCoroutine); if (_isSafeToCallNative) Native_Cleanup(); _isConnecting = false; _isSafeToCallNative = false; } }
    private void OnApplicationQuit() => Disconnect();
    private void OnDestroy() => Disconnect();
}