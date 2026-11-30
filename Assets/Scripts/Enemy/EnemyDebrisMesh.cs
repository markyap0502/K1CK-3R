using UnityEngine;

public sealed class EnemyDebrisMesh : MonoBehaviour
{
    private Mesh mesh;

    public void Initialize(Mesh generatedMesh)
    {
        mesh = generatedMesh;
    }

    private void OnDestroy()
    {
        if (mesh != null)
            Destroy(mesh);
    }
}
