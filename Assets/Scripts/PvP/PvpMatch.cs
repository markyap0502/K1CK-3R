using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

namespace Kicker.Pvp
{
    public enum PvpPhase : byte { Waiting, Ready, Opening, Fighting, SuddenDeath, RoundResult, MatchResult }

    public sealed class PvpMatch : NetworkBehaviour
    {
        public static PvpMatch Instance { get; private set; }
        [SerializeField] private PvpFighter[] playerPrefabs;
        [SerializeField] private Transform[] spawnPoints;
        [SerializeField] private EndlessElevatorDoors[] elevators;
        [SerializeField] private GameObject[] edgeTiles;
        [SerializeField] private Transform[] propHatches;
        [SerializeField] private EndlessFloorTile[] propFloors;
        [SerializeField] private PvpProp[] propPrefabs;
        [SerializeField] private TMP_Text[] clocks;
        [SerializeField] private TMP_Text[] readyPanels;
        [SerializeField] private AudioSource music;
        [SerializeField] private AudioClip elevatorMusic;
        [SerializeField] private AudioClip roundMusic;
        [SerializeField, Min(1f)] private float roundSeconds = 60f;
        [SerializeField, Min(1f)] private float resultSeconds = 5f;
        [SerializeField] private Vector2 propIntervals = new Vector2(12f, 18f);
        [SerializeField, Min(1)] private int maximumProps = 4;

        public readonly NetworkVariable<PvpPhase> Phase = new(PvpPhase.Waiting);
        public readonly NetworkVariable<double> Deadline = new();
        public readonly NetworkVariable<bool> P1Ready = new();
        public readonly NetworkVariable<bool> P2Ready = new();
        public readonly NetworkVariable<int> P1Wins = new();
        public readonly NetworkVariable<int> P2Wins = new();
        public readonly NetworkVariable<int> Winner = new(-1);
        public readonly NetworkVariable<bool> EdgesDropped = new();
        public readonly NetworkVariable<bool> Forfeit = new();
        public PvpFighter[] Fighters { get; } = new PvpFighter[2];
        public bool IsCombat => Phase.Value is PvpPhase.Fighting or PvpPhase.SuddenDeath;
        public bool CanMove => Phase.Value is PvpPhase.Ready or PvpPhase.Opening or PvpPhase.Fighting or PvpPhase.SuddenDeath;
        public bool HasStarted { get; private set; }
        public int RoundNumber => P1Wins.Value + P2Wins.Value + 1;
        public float Remaining => !IsSpawned || Phase.Value is PvpPhase.Waiting or PvpPhase.Ready ? roundSeconds : Mathf.Max(0f, (float)(Deadline.Value - NetworkManager.ServerTime.Time));
        private readonly List<PvpProp> props = new();
        private readonly List<int> hatches = new();
        private readonly HashSet<ulong> loadedClients = new();
        private readonly bool[] exitedElevator = new bool[2];
        private readonly bool[] deliveredSlots = new bool[2];
        private readonly ulong[] participantIds = new ulong[2];
        private double nextProp;
        private bool resetPending;
        private bool reportedSceneReady;

        private void Awake()
        {
            Instance = this;
            PvpNetworkSession.Prepare();
        }

        public override void OnNetworkSpawn()
        {
            Phase.OnValueChanged += PhaseChanged;
            EdgesDropped.OnValueChanged += EdgesChanged;
            ApplyPhase();
            ApplyEdges();
            if (IsServer)
            {
                NetworkManager.OnClientDisconnectCallback += ClientLeft;
                if (IsHost) loadedClients.Add(NetworkManager.LocalClientId);
            }
        }

        private void Update()
        {
            if (!IsSpawned) return;
            UpdatePanels();
            if (!IsServer && IsClient && NetworkManager.IsConnectedClient && !reportedSceneReady)
            { reportedSceneReady = true; ParticipantLoadedRpc(); }
            if (!IsServer) return;
            if (!HasStarted) SpawnParticipants();
            double now = NetworkManager.ServerTime.Time;
            if (Phase.Value == PvpPhase.Opening && now >= Deadline.Value)
            {
                Phase.Value = PvpPhase.Fighting;
                Deadline.Value = now + roundSeconds;
                nextProp = now + 10f;
            }
            if (IsCombat)
            {
                for (int i = 0; i < Fighters.Length; i++)
                {
                    var player = Fighters[i];
                    if (player == null) continue;
                    if (player.IsDead) { AwardRound(1 - i); return; }
                    if (player.FocusPosition.y < -1.1f) { player.Die(); return; }
                    if (!exitedElevator[i] && player.transform.position.x > -9.3f && player.transform.position.x < 14.3f)
                    { exitedElevator[i] = true; CloseElevatorRpc(i); }
                }
                if (!EdgesDropped.Value && Remaining <= 30f) EdgesDropped.Value = true;
                if (now >= nextProp) { DropProp(); nextProp = now + Random.Range(propIntervals.x, propIntervals.y); }
                if (Phase.Value == PvpPhase.Fighting && Remaining <= 0f)
                {
                    float a = Fighters[0].Health.Value, b = Fighters[1].Health.Value;
                    if (Mathf.Approximately(a, b)) Phase.Value = PvpPhase.SuddenDeath;
                    else Fighters[a < b ? 0 : 1].Die();
                }
            }
            else if (Phase.Value == PvpPhase.RoundResult && now >= Deadline.Value && !resetPending)
            { resetPending = true; StartCoroutine(ResetRound()); }
        }

        private void SpawnParticipants()
        {
            foreach (ulong id in NetworkManager.ConnectedClientsIds)
            {
                if (!loadedClients.Contains(id)) continue;
                bool found = false;
                foreach (var participant in Fighters) if (participant != null && participant.OwnerClientId == id) found = true;
                if (found) continue;
                int slot = !deliveredSlots[0] ? 0 : !deliveredSlots[1] ? 1 : -1;
                if (slot < 0) break;
                var fighter = Instantiate(playerPrefabs[slot], spawnPoints[slot].position, spawnPoints[slot].rotation);
                fighter.NetworkObject.SpawnAsPlayerObject(id, true);
                fighter.Slot.Value = slot;
                Fighters[slot] = fighter;
                deliveredSlots[slot] = true;
                participantIds[slot] = id;
                fighter.ResetRound(spawnPoints[slot].position, spawnPoints[slot].rotation);
            }
            if (Fighters[0] != null && Fighters[1] != null && Phase.Value == PvpPhase.Waiting) Phase.Value = PvpPhase.Ready;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ParticipantLoadedRpc(RpcParams rpc = default)
        {
            if (!HasStarted && NetworkManager.ConnectedClients.ContainsKey(rpc.Receive.SenderClientId))
                loadedClients.Add(rpc.Receive.SenderClientId);
        }

        public void Ready(PvpFighter fighter, int slot)
        {
            if (!IsServer || Phase.Value != PvpPhase.Ready || slot < 0 || slot > 1 || Fighters[slot] != fighter) return;
            if (slot == 0) P1Ready.Value = true; else P2Ready.Value = true;
            if (!P1Ready.Value || !P2Ready.Value) return;
            HasStarted = true;
            Phase.Value = PvpPhase.Opening;
            Deadline.Value = NetworkManager.ServerTime.Time + 0.7;
        }

        public void FighterDied(PvpFighter fighter)
        {
            if (IsServer && IsCombat) AwardRound(1 - fighter.Slot.Value);
        }

        private void AwardRound(int winner)
        {
            if (!IsCombat) return;
            Winner.Value = winner;
            if (winner == 0) P1Wins.Value++; else P2Wins.Value++;
            Deadline.Value = NetworkManager.ServerTime.Time + resultSeconds;
            Phase.Value = P1Wins.Value >= 2 || P2Wins.Value >= 2 ? PvpPhase.MatchResult : PvpPhase.RoundResult;
            ClearProps();
        }

        private IEnumerator ResetRound()
        {
            StopAllHatches();
            ClearProps();
            EdgesDropped.Value = false;
            P1Ready.Value = P2Ready.Value = false;
            Winner.Value = -1;
            exitedElevator[0] = exitedElevator[1] = false;
            Phase.Value = PvpPhase.Waiting;
            yield return new WaitForSeconds(0.6f);
            if (!IsSpawned || !IsServer || Phase.Value == PvpPhase.MatchResult) yield break;
            for (int i = 0; i < 2; i++) if (Fighters[i] != null) Fighters[i].ResetRound(spawnPoints[i].position, spawnPoints[i].rotation);
            Deadline.Value = 0;
            Phase.Value = PvpPhase.Ready;
            resetPending = false;
        }

        private void DropProp()
        {
            props.RemoveAll(p => p == null || !p.IsSpawned);
            if (props.Count >= maximumProps) return;
            hatches.Clear();
            for (int i = 0; i < propHatches.Length; i++)
                if (propHatches[i] != null && propFloors[i] != null && propFloors[i].gameObject.activeInHierarchy && !propFloors[i].IsProtected)
                    hatches.Add(i);
            if (hatches.Count == 0) return;
            int index = hatches[Random.Range(0, hatches.Count)];
            OpenHatchRpc(index);
            var bounds = propHatches[index].GetComponent<Renderer>().bounds;
            var prop = Instantiate(propPrefabs[Random.Range(0, propPrefabs.Length)], new Vector3(bounds.center.x, bounds.max.y + 0.1f, bounds.center.z), Quaternion.Euler(0f, Random.Range(0f, 360f), 0f));
            prop.NetworkObject.Spawn(true);
            props.Add(prop);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void OpenHatchRpc(int index) { if (index >= 0 && index < propHatches.Length) StartCoroutine(Hatch(index)); }
        private IEnumerator Hatch(int index)
        {
            propHatches[index].gameObject.SetActive(false);
            yield return new WaitForSeconds(0.8f);
            propHatches[index].gameObject.SetActive(true);
        }
        private void StopAllHatches() { ResetHatchesRpc(); }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void ResetHatchesRpc() { foreach (var hatch in propHatches) if (hatch != null) hatch.gameObject.SetActive(true); }

        private void ClearProps()
        {
            foreach (var prop in props) if (prop != null && prop.IsSpawned) prop.NetworkObject.Despawn();
            props.Clear();
        }

        private void ClientLeft(ulong id)
        {
            if (!IsServer || Phase.Value == PvpPhase.MatchResult) return;
            int departed = -1;
            for (int i = 0; i < 2; i++) if (deliveredSlots[i] && participantIds[i] == id) departed = i;
            if (departed < 0) return;
            Winner.Value = 1 - departed;
            Forfeit.Value = true;
            if (Winner.Value == 0) P1Wins.Value = 2; else P2Wins.Value = 2;
            Phase.Value = PvpPhase.MatchResult;
            ClearProps();
        }

        private void PhaseChanged(PvpPhase before, PvpPhase after) => ApplyPhase();
        private void EdgesChanged(bool before, bool after) => ApplyEdges();
        private void ApplyEdges() { foreach (var tile in edgeTiles) if (tile != null) tile.SetActive(!EdgesDropped.Value); }
        private void ApplyPhase()
        {
            bool open = Phase.Value is PvpPhase.Opening or PvpPhase.Fighting or PvpPhase.SuddenDeath;
            foreach (var elevator in elevators) elevator.SetOpen(open);
            if (music == null) return;
            AudioClip clip = Phase.Value is PvpPhase.Fighting or PvpPhase.SuddenDeath ? roundMusic : elevatorMusic;
            if (music.clip != clip || !music.isPlaying) { music.clip = clip; music.loop = true; music.Play(); }
        }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void CloseElevatorRpc(int slot) { elevators[slot].SetOpen(false); }

        private void UpdatePanels()
        {
            string time = Phase.Value == PvpPhase.SuddenDeath ? "SUDDEN DEATH" : $"{Mathf.CeilToInt(Remaining) / 60:00}:{Mathf.CeilToInt(Remaining) % 60:00}";
            foreach (var clock in clocks) if (clock != null) clock.text = time;
            for (int i = 0; i < readyPanels.Length; i++) if (readyPanels[i] != null)
                readyPanels[i].text = (i < readyPanels.Length / 2 ? P1Ready.Value : P2Ready.Value) ? "READY" : "KICK TO READY";
        }

        public override void OnNetworkDespawn()
        {
            StopAllCoroutines();
            Phase.OnValueChanged -= PhaseChanged; EdgesDropped.OnValueChanged -= EdgesChanged;
            if (IsServer) NetworkManager.OnClientDisconnectCallback -= ClientLeft;
            if (Instance == this) Instance = null;
        }
        public override void OnDestroy() { if (Instance == this) Instance = null; base.OnDestroy(); }
    }
}
