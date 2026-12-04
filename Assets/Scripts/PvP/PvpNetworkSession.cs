using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Kicker.Pvp
{
    [RequireComponent(typeof(NetworkManager), typeof(UnityTransport))]
    [DefaultExecutionOrder(100)]
    public sealed class PvpNetworkSession : MonoBehaviour
    {
        public static PvpNetworkSession Instance { get; private set; }
        public static string DisconnectReason { get; private set; }
        public UnityTransport Transport => GetComponent<UnityTransport>();
        public NetworkManager Manager { get; private set; }
        public ISession Room { get; private set; }
        public bool Busy { get; private set; }
        public bool Transitioning => loadingMatch;
        public string Status { get; private set; } = "Host a private room or enter a friend's code.";
        public string Error { get; private set; }
        public bool CanStart => !Busy && !leaving && !loadingMatch && string.IsNullOrEmpty(DisconnectReason) && Room != null && Room.IsHost &&
            Room.State == SessionState.Connected && Manager.IsHost && Manager.ConnectedClientsIds.Count == 2;
        private static Task authentication;
        private static ISession pendingCleanup;
        private CancellationTokenSource connecting;
        private Coroutine connectionTimeout;
        private Task operation = Task.CompletedTask;
        private Task closing;
        private bool leaving;
        private bool enteredMatch;
        private bool previousRunInBackground;
        private bool loadingMatch;

        public static PvpNetworkSession Prepare()
        {
            if (Instance != null) return Instance;
            if (NetworkManager.Singleton != null)
                throw new System.InvalidOperationException("A different NetworkManager already owns the connection.");
            return Instantiate(Resources.Load<GameObject>("PvP Network")).GetComponent<PvpNetworkSession>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            Manager = GetComponent<NetworkManager>();
            previousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            DontDestroyOnLoad(gameObject);
            // The knockback state replaces ragdoll pose replication; both peers need this layout.
            Manager.NetworkConfig.ProtocolVersion = 102;
            Manager.NetworkConfig.TickRate = 30;
            Manager.NetworkConfig.EnableSceneManagement = true;
            Manager.NetworkConfig.ConnectionApproval = true;
            Manager.NetworkConfig.PlayerPrefab = null;
            // The SDK selects RelayProtocol.WSS on Web; the UTP driver must use the same interface.
            Transport.UseWebSockets = RelayProtocol.Default == RelayProtocol.WSS;
            Manager.ConnectionApprovalCallback = Approve;
            Manager.OnClientDisconnectCallback += Disconnected;
            Manager.OnTransportFailure += TransportFailed;
            SceneManager.sceneLoaded += SceneLoaded;
            DisconnectReason = null;
        }

        public Task CreateRoomAsync() => ConnectAsync(null);
        public Task JoinRoomAsync(string code) => ConnectAsync(code);

        private Task ConnectAsync(string code)
        {
            if (Busy || Room != null || leaving || !AllowedScene()) return Task.CompletedTask;
            if (code != null)
            {
                code = code.Trim().ToUpperInvariant();
                if (code.Length < 4 || code.Length > 12 || code.Any(c => !(c >= 'A' && c <= 'Z' || c >= '0' && c <= '9')))
                {
                    Error = "Enter the letters and numbers of the host's room code.";
                    return Task.CompletedTask;
                }
            }
            Busy = true;
            Error = null;
            DisconnectReason = null;
            connecting = new CancellationTokenSource();
            connectionTimeout = StartCoroutine(ConnectionTimeout(connecting));
            operation = ConnectCoreAsync(code, connecting.Token);
            return operation;
        }

        private async Task ConnectCoreAsync(string code, CancellationToken token)
        {
            try
            {
                Status = "Connecting to online services...";
                if (authentication == null || authentication.IsFaulted || authentication.IsCanceled)
                    authentication = AuthenticateAsync();
                // Initialization can finish after cancellation, but must never start a stale connection.
                await WaitForAuthenticationAsync(authentication, token);
                token.ThrowIfCancellationRequested();
                if (pendingCleanup != null)
                {
                    Status = "Finishing the previous connection...";
                    await LeaveCloudRoomAsync(pendingCleanup);
                    pendingCleanup = null;
                    token.ThrowIfCancellationRequested();
                }
                Status = code == null ? "Creating your room..." : "Joining room...";
                Room = code == null
                    ? await MultiplayerService.Instance.CreateSessionAsync(new SessionOptions
                    {
                        Name = "K1CK-3R 1v1", Type = "kicker-pvp", MaxPlayers = 2, IsPrivate = true
                    }.WithRelayNetwork(), token)
                    : await MultiplayerService.Instance.JoinSessionByCodeAsync(code,
                        new JoinSessionOptions { Type = "kicker-pvp" }, token);
                token.ThrowIfCancellationRequested();
                Room.Deleted += RoomLost;
                Room.RemovedFromSession += RoomLost;
                Room.StateChanged += RoomStateChanged;
                Error = null;
                Status = Room.IsHost ? "Share your code with the other player." : "Connected. Waiting for the host to start.";
            }
            catch (OperationCanceledException)
            {
                Error = leaving ? null : "The connection timed out. Please try again.";
                await ReleaseRoomAsync();
            }
            catch (Exception exception)
            {
                Error = FriendlyError(exception);
                Debug.LogWarning($"PvP connection failed: {exception.GetType().Name}: {exception.Message}");
                await ReleaseRoomAsync();
            }
            finally
            {
                Busy = false;
                if (connectionTimeout != null) StopCoroutine(connectionTimeout);
                connectionTimeout = null;
                connecting.Dispose();
                connecting = null;
            }
        }

        private IEnumerator ConnectionTimeout(CancellationTokenSource attempt)
        {
            yield return new WaitForSecondsRealtime(60f);
            if (connecting == attempt && Busy && !leaving) attempt.Cancel();
        }

        private static async Task AuthenticateAsync()
        {
            if (UnityServices.State != ServicesInitializationState.Initialized)
            {
                // Independent processes need independent identities, including two builds on one computer.
                var options = new InitializationOptions().SetProfile("pvp_" + Guid.NewGuid().ToString("N").Substring(0, 16));
                await UnityServices.InitializeAsync(options);
            }
            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        private static async Task WaitForAuthenticationAsync(Task task, CancellationToken token)
        {
            var cancelled = new TaskCompletionSource<bool>();
            using (token.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, cancelled.Task) != task) token.ThrowIfCancellationRequested();
                await task;
            }
        }

        public async Task StartRoomMatchAsync()
        {
            if (!CanStart || loadingMatch) return;
            Busy = true;
            loadingMatch = true;
            Error = null;
            Status = "Entering the arena...";
            operation = StartMatchCoreAsync();
            await operation;
        }

        private async Task StartMatchCoreAsync()
        {
            try
            {
                var host = Room.AsHost();
                host.IsLocked = true;
                await host.SavePropertiesAsync();
                if (leaving) return;
                if (!Manager.IsHost || Manager.ConnectedClientsIds.Count != 2)
                    throw new InvalidOperationException("The other player disconnected. Invite them again.");
                var result = Manager.SceneManager.LoadScene("Multiplayer", LoadSceneMode.Single);
                if (result != SceneEventProgressStatus.Started)
                    throw new InvalidOperationException("The arena could not be loaded. Please try again.");
            }
            catch (Exception exception)
            {
                Error = FriendlyError(exception);
                loadingMatch = false;
                if (Room != null && Room.IsHost && !leaving)
                {
                    try { Room.AsHost().IsLocked = false; await Room.AsHost().SavePropertiesAsync(); }
                    catch (Exception) { Error = "The room connection was lost. Leave and create another room."; }
                }
            }
            finally { Busy = false; }
        }

        private bool AllowedScene() => SceneManager.GetActiveScene().name is "Main Menu" or "Multiplayer";

        private void Approve(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            bool full = Manager.ConnectedClientsIds.Count >= 2;
            bool started = PvpMatch.Instance != null && (PvpMatch.Instance.HasStarted || PvpMatch.Instance.Phase.Value == PvpPhase.MatchResult);
            response.Approved = !leaving && AllowedScene() && !full && !started && !loadingMatch;
            response.CreatePlayerObject = false;
            response.Pending = false;
            response.Reason = full ? "This 1v1 match is full." : started || loadingMatch ? "The match has already started." : "PvP is unavailable in this scene.";
        }

        private void Disconnected(ulong client)
        {
            if (!leaving && !Manager.IsServer && client == Manager.LocalClientId)
            {
                DisconnectReason = string.IsNullOrWhiteSpace(Manager.DisconnectReason) ? "The host disconnected." : Manager.DisconnectReason;
                Error = DisconnectReason;
            }
        }

        private void RoomLost()
        {
            if (leaving) return;
            Error = DisconnectReason = "The host closed the room or the connection was lost.";
        }

        private void RoomStateChanged(SessionState state)
        {
            if (state == SessionState.Deleted || state == SessionState.Disconnected) RoomLost();
        }

        private void TransportFailed()
        {
            if (!leaving) Error = DisconnectReason = "The network connection was lost. Leave the room and try again.";
        }

        private void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == "Multiplayer") { enteredMatch = true; return; }
            if (scene.name != "Main Menu" || enteredMatch) _ = CloseAsync();
        }

        public async void LeaveToMenu()
        {
            if (leaving) return;
            await CloseAsync();
            GameSceneManager.Instance.GoToMainMenu();
        }

        public Task CloseAsync()
        {
            if (closing != null) return closing;
            leaving = true;
            Status = "Leaving room...";
            connecting?.Cancel();
            closing = CloseCoreAsync();
            return closing;
        }

        private async Task CloseCoreAsync()
        {
            await operation;
            await ReleaseRoomAsync();
            Destroy(gameObject);
            while (this != null) await Task.Yield();
        }

        private async Task ReleaseRoomAsync()
        {
            var room = Room;
            Room = null;
            if (room != null)
            {
                room.Deleted -= RoomLost;
                room.RemovedFromSession -= RoomLost;
                room.StateChanged -= RoomStateChanged;
                try
                {
                    await LeaveCloudRoomAsync(room);
                }
                catch (Exception exception)
                {
                    pendingCleanup = room;
                    Debug.LogWarning("PvP room cleanup: " + exception.Message);
                }
                // A deleted room or a failed lobby request can leave the SDK's network handler alive.
                // Release that handler before destroying the manager so the next connection can start.
                if (room.Network.State != NetworkState.Stopped)
                {
                    try { await room.Network.NetworkHandler.StopAsync(); }
                    catch (Exception exception) { Debug.LogWarning("PvP network cleanup: " + exception.Message); }
                }
            }
            // The SDK owns normal shutdown; this only covers partial startup or lost/deleted rooms.
            if (Manager != null && Manager.IsListening) Manager.Shutdown();
            while (Manager != null && Manager.ShutdownInProgress) await Task.Yield();
        }

        private static async Task LeaveCloudRoomAsync(ISession room)
        {
            if (room.State == SessionState.Deleted) return;
            try
            {
                if (room.IsHost) await room.AsHost().DeleteAsync();
                else await room.LeaveAsync();
            }
            catch (SessionException exception) when (exception.Error == SessionError.SessionNotFound ||
                exception.Error == SessionError.SessionDeleted || exception.Error == SessionError.InvalidOperation)
            {
                // Already removed/deleted remotely. No cloud membership remains to give up.
            }
        }

        private static string FriendlyError(Exception exception)
        {
            if (exception is SessionException sessionException)
            {
                if (sessionException.Message.IndexOf("full", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sessionException.Message.IndexOf("locked", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "This room is full or has already started.";
                switch (sessionException.Error)
                {
                    case SessionError.SessionNotFound:
                    case SessionError.SessionDeleted: return "Room not found. Check the code or ask the host for a new one.";
                    case SessionError.Forbidden: return "This room is full or has already started.";
                    case SessionError.InvalidParameter:
                    case SessionError.InvalidSessionIdentifier: return "That room code is invalid. Check it and try again.";
                    case SessionError.RateLimitExceeded: return "Too many attempts. Please wait a moment and try again.";
                    case SessionError.NotAuthorized: return "Online sign-in failed. Check the project's online services setup.";
                }
            }
            if (exception is InvalidOperationException) return exception.Message;
            return "Could not connect. Check your internet connection and try again.";
        }

        private void OnDestroy()
        {
            if (Instance != this) return;
            SceneManager.sceneLoaded -= SceneLoaded;
            if (Manager != null)
            {
                Manager.OnClientDisconnectCallback -= Disconnected;
                Manager.OnTransportFailure -= TransportFailed;
            }
            Application.runInBackground = previousRunInBackground;
            Instance = null;
        }
    }
}
