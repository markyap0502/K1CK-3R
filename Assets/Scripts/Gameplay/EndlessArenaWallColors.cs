using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class EndlessArenaWallColors : MonoBehaviour
{
    [SerializeField] private EndlessLevelController level;
    [SerializeField] private Renderer[] arenaWalls;
    [SerializeField] private Color[] roundColors =
    {
        new Color(0.25f, 0.6f, 0.75f), new Color(0.65f, 0.35f, 0.75f),
        new Color(0.75f, 0.45f, 0.25f), new Color(0.3f, 0.65f, 0.4f),
        new Color(0.75f, 0.3f, 0.4f), new Color(0.35f, 0.45f, 0.8f)
    };

    private sealed class Slot
    {
        public Renderer Renderer;
        public int Index;
        public int Property;
        public MaterialPropertyBlock Original;
    }

    private readonly List<Slot> slots = new();
    private MaterialPropertyBlock working;
    private int lastColor = -1;

    private void Awake()
    {
        working = new MaterialPropertyBlock();
        foreach (Renderer renderer in arenaWalls)
        {
            if (renderer == null) continue;
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material material = materials[i];
                if (material == null) continue;
                string property = material.HasProperty("_BaseColor") ? "_BaseColor" : material.HasProperty("_Color") ? "_Color" : null;
                if (property == null) continue;
                var original = new MaterialPropertyBlock();renderer.GetPropertyBlock(original, i);
                slots.Add(new Slot { Renderer = renderer, Index = i, Property = Shader.PropertyToID(property), Original = original });
            }
        }
    }

    private void OnEnable()
    {
        if (level != null) level.RoundPrepared += ChangeRoundColor;
    }

    public void ChangeRoundColor()
    {
        if (roundColors == null || roundColors.Length == 0) return;
        int selected = roundColors.Length == 1 ? 0 : Random.Range(0, roundColors.Length - (lastColor >= 0 ? 1 : 0));
        if (lastColor >= 0 && roundColors.Length > 1 && selected >= lastColor) selected++;
        lastColor = selected;
        foreach (Slot slot in slots)
        {
            if (slot.Renderer == null) continue;
            working.Clear();slot.Renderer.GetPropertyBlock(working, slot.Index);
            working.SetColor(slot.Property, roundColors[selected]);
            slot.Renderer.SetPropertyBlock(working, slot.Index);
        }
    }

    private void OnDisable()
    {
        if (level != null) level.RoundPrepared -= ChangeRoundColor;
        foreach (Slot slot in slots)
            if (slot.Renderer != null) slot.Renderer.SetPropertyBlock(slot.Original.isEmpty ? null : slot.Original, slot.Index);
    }
}
