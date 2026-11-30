using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class SandboxPlayerSetup
{
    [MenuItem("Tools/Sandbox/Set Up Player and Camera")]
    private static void SetUpPlayerAndCamera()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != "Assets/Scenes/Sandbox.unity")
        {
            Debug.LogWarning("Open Sandbox and make it the active scene first.");
            return;
        }

        GameObject[] roots = scene.GetRootGameObjects();
        GameObject player = Array.Find(roots, obj => obj.name == "Player");
        GameObject cameraObject = Array.Find(roots, obj => obj.name == "Main Camera" && obj.GetComponent<Camera>() != null);

        if (player == null || cameraObject == null)
        {
            Debug.LogWarning("Sandbox requires the Player and Main Camera root objects.");
            return;
        }

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Set Up Sandbox Player and Camera");

        PlayerController playerController = player.GetComponent<PlayerController>();
        if (playerController == null)
            playerController = Undo.AddComponent<PlayerController>(player);

        ThirdPersonCamera thirdPersonCamera = cameraObject.GetComponent<ThirdPersonCamera>();
        if (thirdPersonCamera == null)
            thirdPersonCamera = Undo.AddComponent<ThirdPersonCamera>(cameraObject);

        Animator animator = player.GetComponentInChildren<Animator>();

        SerializedObject movement = new SerializedObject(playerController);
        movement.FindProperty("cameraTransform").objectReferenceValue = cameraObject.transform;
        movement.FindProperty("animator").objectReferenceValue = animator;
        movement.ApplyModifiedProperties();

        SerializedObject camera = new SerializedObject(thirdPersonCamera);
        camera.FindProperty("target").objectReferenceValue = player.transform;
        camera.ApplyModifiedProperties();

        if (animator != null && animator.applyRootMotion)
        {
            Undo.RecordObject(animator, "Disable Animator Root Motion");
            animator.applyRootMotion = false;
            PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        Undo.CollapseUndoOperations(undoGroup);
        Selection.activeGameObject = player;
    }

    [MenuItem("Tools/Sandbox/Set Up Player and Camera", true)]
    private static bool ValidateSetup()
    {
        return !EditorApplication.isPlayingOrWillChangePlaymode &&
               SceneManager.GetActiveScene().path == "Assets/Scenes/Sandbox.unity";
    }
}
