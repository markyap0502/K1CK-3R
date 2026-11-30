using System.Collections.Generic;
using System.Linq;
using UnityEngine;

[DisallowMultipleComponent]
public class RagdollDeathEffects : MonoBehaviour
{
    [SerializeField] private GameObject explosionPrefab;
    [SerializeField, Min(0.01f)] private float explosionScale = 0.6f;
    [SerializeField, Min(0.1f)] private float explosionLifetime = 8f;
    [SerializeField] private bool detachLimbs = true;
    [SerializeField, Min(0.1f)] private float debrisLifetime = 6f;
    [SerializeField, Min(0f)] private float debrisImpulse = 8f;
    [SerializeField, Min(0.1f)] private float explosionRadius = 3f;

    private bool exploded;
    private bool automaticCleanup;
    private MaterialPropertyBlock debrisProperties;
    protected virtual EnemyPool ExplosionPool => EnemyPool.Instance;
    protected virtual bool DetachHeadOnly => false;
    private float returnAt;
    private SkinnedMeshRenderer[] originalRenderers;
    private bool[] rendererVisibility;
    private readonly Dictionary<SkinnedMeshRenderer, Dictionary<Rigidbody, DebrisPiece>> cachedPieces = new();
    private readonly Dictionary<SkinnedMeshRenderer, Mesh> bakedMeshes = new();
    private readonly Dictionary<SkinnedMeshRenderer, Mesh> originalMeshes = new();
    private readonly Dictionary<SkinnedMeshRenderer, Mesh> headlessMeshes = new();
    private Rigidbody headBody;
    private readonly List<Vector3> bakedVertices = new();
    private readonly List<Vector3> bakedNormals = new();
    private readonly List<Vector4> bakedTangents = new();
    private bool initialized;
    private bool canDetach;
    private DebrisPiece[] allPieces;

    private sealed class DebrisPiece
    {
        public GameObject Object;
        public Rigidbody Body;
        public Mesh Mesh;
        public Rigidbody Source;
        public MeshRenderer Renderer;
        public Collider[] Colliders;
        public int[] SourceVertices;
        public Vector3[] Vertices;
        public Vector3[] Normals;
        public Vector4[] Tangents;
        public int MaterialCount;
    }

    protected virtual void Awake()
    {
        Prewarm();
    }

    public void Prewarm()
    {
        if (initialized)
            return;
        initialized = true;
        originalRenderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        rendererVisibility = originalRenderers.Select(renderer => renderer.enabled).ToArray();
        Rigidbody[] bodies = GetComponentsInChildren<Rigidbody>(true).Where(body => body.transform != transform).ToArray();
        if (DetachHeadOnly)
        {
            Animator animator = GetComponentInChildren<Animator>(true);
            Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            headBody = head != null ? head.GetComponent<Rigidbody>() : null;
        }
        canDetach = detachLimbs && bodies.Length > 0 && originalRenderers.Length > 0 &&
                    (!DetachHeadOnly || headBody != null) &&
                    originalRenderers.All(renderer => renderer.sharedMesh != null && renderer.sharedMesh.isReadable);
        if (canDetach)
            foreach (SkinnedMeshRenderer renderer in originalRenderers)
                if (renderer.enabled)
                    PrepareRenderer(renderer, bodies);
        allPieces = cachedPieces.Values.SelectMany(parts => parts.Values).ToArray();
    }

    public void Explode(Rigidbody[] bodies, Vector3 position, bool autoCleanup = true)
    {
        if (exploded)
            return;
        Prewarm();
        exploded = true;
        automaticCleanup = autoCleanup;
        returnAt = Time.time + debrisLifetime;
        PooledRoundObject.ApplyDeathExplosion(position, debrisImpulse, explosionRadius);

        if (explosionPrefab != null)
        {
            EnemyPool pool = ExplosionPool;
            if (pool != null)
                pool.SpawnExplosion(position, Quaternion.identity, explosionScale, explosionLifetime);
            else
            {
                var effect = new GameObject("Death Explosion");
                effect.SetActive(false);
                effect.transform.SetPositionAndRotation(position, Quaternion.identity);
                effect.transform.localScale = Vector3.one * explosionScale;
                Instantiate(explosionPrefab, effect.transform);
                PooledExplosion lifetime = effect.AddComponent<PooledExplosion>();
                effect.SetActive(true);
                lifetime.Play(null, explosionLifetime);
            }
        }

        if (canDetach)
        {
            foreach (SkinnedMeshRenderer renderer in originalRenderers)
                if (cachedPieces.ContainsKey(renderer) && renderer.gameObject.activeInHierarchy)
                    UpdateDeathPose(renderer);
            // Preserve the original skeleton and joints for the next use of this character.
            foreach (Rigidbody body in bodies)
            {
                if (DetachHeadOnly)
                {
                    // Keep the corpse intact and simulated, with an invisible head bone supporting its joints.
                    if (body == headBody)
                    {
                        body.detectCollisions = false;
                        foreach (Collider collider in body.GetComponents<Collider>()) collider.enabled = false;
                    }
                    continue;
                }
                if (!body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                RagdollPhysics.SetActive(body, false);
                foreach (Collider collider in body.GetComponents<Collider>())
                    collider.enabled = false;
            }

            for (int i = 0; i < allPieces.Length; i++)
                for (int j = i + 1; j < allPieces.Length; j++)
                    foreach (Collider a in allPieces[i].Colliders)
                        foreach (Collider b in allPieces[j].Colliders)
                            Physics.IgnoreCollision(a, b);
            foreach (DebrisPiece piece in allPieces)
                if (piece.Object.activeSelf)
                {
                    if (DetachHeadOnly)
                        foreach (Collider headCollider in piece.Colliders)
                            foreach (Rigidbody body in bodies)
                                foreach (Collider bodyCollider in body.GetComponents<Collider>())
                                    if (bodyCollider.enabled)
                                        Physics.IgnoreCollision(headCollider, bodyCollider);
                    ApplyExplosion(piece.Body, position);
                }
        }
        else
        {
            if (!DetachHeadOnly)
                foreach (Rigidbody body in bodies)
                    ApplyExplosion(body, position);
        }
    }

    private void ApplyExplosion(Rigidbody body, Vector3 position)
    {
        body.WakeUp();
        body.AddExplosionForce(debrisImpulse, position, explosionRadius, 0.7f, ForceMode.VelocityChange);
        body.AddTorque(Random.onUnitSphere * 3f, ForceMode.VelocityChange);
    }

    protected virtual void Update()
    {
        if (!exploded || !automaticCleanup || Time.time < returnAt)
            return;
        OnLifetimeExpired();
    }

    protected virtual void OnLifetimeExpired()
    {
        ResetForPool();
    }

    public Transform GetDetachedBody(Rigidbody source)
    {
        if (source == null)
            return null;
        foreach (var pieces in cachedPieces.Values)
            if (pieces.TryGetValue(source, out DebrisPiece piece) && piece.Object.activeSelf)
                return piece.Object.transform;
        return null;
    }

    public void ResetForPool()
    {
        exploded = false;
        foreach (var parts in cachedPieces.Values)
            foreach (DebrisPiece piece in parts.Values)
            {
                RagdollPhysics.SetActive(piece.Body, false);
                piece.Object.SetActive(false);
                piece.Object.transform.SetParent(transform, false);
            }
        if (originalRenderers != null)
            for (int i = 0; i < originalRenderers.Length; i++)
            {
                if (originalMeshes.TryGetValue(originalRenderers[i], out Mesh original))
                    originalRenderers[i].sharedMesh = original;
                originalRenderers[i].enabled = rendererVisibility[i];
            }
    }

    private void PrepareRenderer(SkinnedMeshRenderer renderer, Rigidbody[] bodies)
    {
        if (bodies.Length == 0)
            return;

        Mesh baked = renderer.sharedMesh;
        var poseMesh = new Mesh { name = renderer.name + " Cached Death Pose" };
        poseMesh.MarkDynamic();
        renderer.BakeMesh(poseMesh);
        bakedMeshes.Add(renderer, poseMesh);
        bakedVertices.Capacity = Mathf.Max(bakedVertices.Capacity, baked.vertexCount);
        bakedNormals.Capacity = Mathf.Max(bakedNormals.Capacity, baked.vertexCount);
        bakedTangents.Capacity = Mathf.Max(bakedTangents.Capacity, baked.vertexCount);
        BoneWeight[] weights = renderer.sharedMesh.boneWeights;
        Transform[] bones = renderer.bones;
        var bodySet = new HashSet<Rigidbody>(bodies);
        Rigidbody[] boneOwners = bones.Select(bone => bone != null ? bone.GetComponentInParent<Rigidbody>(true) : null).ToArray();
        Rigidbody[] vertexOwners = new Rigidbody[baked.vertexCount];
        for (int i = 0; i < vertexOwners.Length; i++)
        {
            BoneWeight weight = weights[i];
            int boneIndex = weight.boneIndex0;
            float influence = weight.weight0;
            if (weight.weight1 > influence) { influence = weight.weight1; boneIndex = weight.boneIndex1; }
            if (weight.weight2 > influence) { influence = weight.weight2; boneIndex = weight.boneIndex2; }
            if (weight.weight3 > influence) { boneIndex = weight.boneIndex3; }
            Rigidbody owner = boneIndex < boneOwners.Length ? boneOwners[boneIndex] : null;
            vertexOwners[i] = owner != null && bodySet.Contains(owner) ? owner : bodies[0];
        }

        var parts = new Dictionary<Rigidbody, List<int>[]>();
        var intactTriangles = new List<int>[baked.subMeshCount];
        for (int i = 0; i < intactTriangles.Length; i++) intactTriangles[i] = new List<int>();
        if (!cachedPieces.TryGetValue(renderer, out Dictionary<Rigidbody, DebrisPiece> reusable))
        {
            reusable = new Dictionary<Rigidbody, DebrisPiece>();
            cachedPieces.Add(renderer, reusable);
        }
        for (int submesh = 0; submesh < baked.subMeshCount; submesh++)
        {
            int[] triangles = baked.GetTriangles(submesh);
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Rigidbody a = vertexOwners[triangles[i]];
                Rigidbody b = vertexOwners[triangles[i + 1]];
                Rigidbody c = vertexOwners[triangles[i + 2]];
                Rigidbody owner = b == c ? b : a;
                if (DetachHeadOnly && owner != headBody)
                {
                    intactTriangles[submesh].Add(triangles[i]);
                    intactTriangles[submesh].Add(triangles[i + 1]);
                    intactTriangles[submesh].Add(triangles[i + 2]);
                    continue;
                }
                if (!parts.TryGetValue(owner, out List<int>[] submeshes))
                {
                    submeshes = Enumerable.Range(0, baked.subMeshCount).Select(_ => new List<int>()).ToArray();
                    parts.Add(owner, submeshes);
                }
                submeshes[submesh].Add(triangles[i]);
                submeshes[submesh].Add(triangles[i + 1]);
                submeshes[submesh].Add(triangles[i + 2]);
            }
        }

        if (DetachHeadOnly)
        {
            Mesh headless = Instantiate(baked);
            headless.name = renderer.name + " Pooled Headless Body";
            for (int i = 0; i < intactTriangles.Length; i++) headless.SetTriangles(intactTriangles[i], i, false);
            originalMeshes.Add(renderer, baked);
            headlessMeshes.Add(renderer, headless);
        }

        foreach (var part in parts)
        {
            var remap = new Dictionary<int, int>();
            var sourceIndices = new List<int>();
            foreach (List<int> triangles in part.Value)
                for (int i = 0; i < triangles.Count; i++)
                {
                    int original = triangles[i];
                    if (!remap.TryGetValue(original, out int compact))
                    {
                        compact = sourceIndices.Count;
                        remap.Add(original, compact);
                        sourceIndices.Add(original);
                    }
                    triangles[i] = compact;
                }
            if (!reusable.TryGetValue(part.Key, out DebrisPiece debris))
            {
                var visual = new GameObject(part.Key.name + " Pooled Debris");
                visual.SetActive(false);
                visual.layer = renderer.gameObject.layer;
                visual.transform.SetParent(transform, false);
                int vertexCount = sourceIndices.Count;
                Mesh generated = new Mesh { name = part.Key.name + " Debris",
                    indexFormat = vertexCount > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                generated.MarkDynamic();
                generated.vertices = new Vector3[vertexCount];
                generated.normals = new Vector3[vertexCount];
                generated.tangents = new Vector4[vertexCount];
                for (int channel = 0; channel < 8; channel++)
                {
                    var sourceUvs = new List<Vector4>();
                    baked.GetUVs(channel, sourceUvs);
                    if (sourceUvs.Count == baked.vertexCount)
                    {
                        var compactUvs = new List<Vector4>(vertexCount);
                        foreach (int sourceIndex in sourceIndices) compactUvs.Add(sourceUvs[sourceIndex]);
                        generated.SetUVs(channel, compactUvs);
                    }
                }
                Color32[] colors = baked.colors32;
                if (colors.Length == baked.vertexCount)
                    generated.colors32 = sourceIndices.Select(index => colors[index]).ToArray();
                generated.subMeshCount = baked.subMeshCount;
                for (int submesh = 0; submesh < generated.subMeshCount; submesh++)
                    generated.SetTriangles(part.Value[submesh], submesh, false);
                visual.AddComponent<MeshFilter>().sharedMesh = generated;
                MeshRenderer pieceRenderer = visual.AddComponent<MeshRenderer>();
                pieceRenderer.sharedMaterials = renderer.sharedMaterials;
                pieceRenderer.shadowCastingMode = renderer.shadowCastingMode;
                visual.AddComponent<EnemyDebrisMesh>().Initialize(generated);
                Rigidbody physics = visual.AddComponent<Rigidbody>();
                physics.mass = part.Key.mass;
                physics.linearDamping = part.Key.linearDamping;
                physics.angularDamping = part.Key.angularDamping;
                physics.isKinematic = true;
                physics.detectCollisions = false;
                foreach (Collider source in part.Key.GetComponents<Collider>())
                    CopyCollider(source, visual);
                debris = new DebrisPiece { Object = visual, Body = physics, Mesh = generated,
                    Source = part.Key, Renderer = pieceRenderer, Colliders = visual.GetComponents<Collider>(),
                    SourceVertices = sourceIndices.ToArray(), Vertices = new Vector3[vertexCount],
                    Normals = new Vector3[vertexCount], Tangents = new Vector4[vertexCount],
                    MaterialCount = pieceRenderer.sharedMaterials.Length };
                reusable.Add(part.Key, debris);
            }
        }
    }

    private void UpdateDeathPose(SkinnedMeshRenderer renderer)
    {
        Mesh baked = bakedMeshes[renderer];
        renderer.BakeMesh(baked);
        baked.GetVertices(bakedVertices);
        baked.GetNormals(bakedNormals);
        baked.GetTangents(bakedTangents);
        bool hasNormals = bakedNormals.Count == bakedVertices.Count;
        bool hasTangents = bakedTangents.Count == bakedVertices.Count;
        foreach (DebrisPiece debris in cachedPieces[renderer].Values)
        {
            Mesh piece = debris.Mesh;
            CopyAppearance(renderer, debris.Renderer, debris.MaterialCount);
            Rigidbody source = debris.Source;
            Matrix4x4 toBone = source.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            Matrix4x4 normalMatrix = toBone.inverse.transpose;
            for (int i = 0; i < debris.SourceVertices.Length; i++)
            {
                int index = debris.SourceVertices[i];
                debris.Vertices[i] = toBone.MultiplyPoint3x4(bakedVertices[index]);
                if (hasNormals) debris.Normals[i] = normalMatrix.MultiplyVector(bakedNormals[index]).normalized;
                if (hasTangents)
                {
                    Vector4 tangent = bakedTangents[index];
                    Vector3 direction = toBone.MultiplyVector(new Vector3(tangent.x, tangent.y, tangent.z)).normalized;
                    debris.Tangents[i] = new Vector4(direction.x, direction.y, direction.z, tangent.w);
                }
            }
            piece.vertices = debris.Vertices;
            if (hasNormals) piece.normals = debris.Normals;
            if (hasTangents) piece.tangents = debris.Tangents;
            piece.RecalculateBounds();

            debris.Object.transform.SetParent(null, true);
            debris.Object.transform.SetPositionAndRotation(source.position, source.rotation);
            debris.Object.transform.localScale = source.transform.lossyScale;
            debris.Object.SetActive(true);
            RagdollPhysics.SetActive(debris.Body, true);
            debris.Body.linearVelocity = source.linearVelocity;
            debris.Body.angularVelocity = source.angularVelocity;
        }

        if (DetachHeadOnly)
            renderer.sharedMesh = headlessMeshes[renderer];
        else
            renderer.enabled = false;
    }

    private void CopyAppearance(Renderer source, Renderer destination, int materialCount)
    {
        if (debrisProperties == null)
            debrisProperties = new MaterialPropertyBlock();
        source.GetPropertyBlock(debrisProperties);
        destination.SetPropertyBlock(debrisProperties.isEmpty ? null : debrisProperties);
        for (int i = 0; i < materialCount; i++)
        {
            source.GetPropertyBlock(debrisProperties, i);
            destination.SetPropertyBlock(debrisProperties.isEmpty ? null : debrisProperties, i);
        }
    }

    private static void CopyCollider(Collider source, GameObject destination)
    {
        Collider copy = null;
        if (source is CapsuleCollider capsule)
        {
            var shape = destination.AddComponent<CapsuleCollider>();
            shape.center = capsule.center;
            shape.radius = capsule.radius;
            shape.height = capsule.height;
            shape.direction = capsule.direction;
            copy = shape;
        }
        else if (source is BoxCollider box)
        {
            var shape = destination.AddComponent<BoxCollider>();
            shape.center = box.center;
            shape.size = box.size;
            copy = shape;
        }
        else if (source is SphereCollider sphere)
        {
            var shape = destination.AddComponent<SphereCollider>();
            shape.center = sphere.center;
            shape.radius = sphere.radius;
            copy = shape;
        }
        if (copy != null)
            copy.sharedMaterial = source.sharedMaterial;
    }

    protected virtual void OnDestroy()
    {
        foreach (Mesh baked in bakedMeshes.Values)
            if (baked != null)
                Destroy(baked);
        foreach (Mesh headless in headlessMeshes.Values)
            if (headless != null)
                Destroy(headless);
        foreach (var parts in cachedPieces.Values)
            foreach (DebrisPiece piece in parts.Values)
                if (piece.Object != null)
                    Destroy(piece.Object);
    }
}
