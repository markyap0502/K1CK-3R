using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class EnemyHealthTint : MonoBehaviour
{
    [SerializeField] private Color damagedColor = new Color(1f, 0.03f, 0.03f, 1f);

    private sealed class MaterialSlot
    {
        public Renderer Renderer;
        public int Index;
        public int Property;
        public Color OriginalColor;
        public Texture OriginalTexture;
        public MaterialPropertyBlock OriginalOverrides;
        public Texture2D Palette;
        public Color[] OriginalPixels;
        public Color[] Pixels;
    }

    private readonly List<MaterialSlot> slots = new();
    private MaterialPropertyBlock working;
    private bool initialized;
    private float lastHealth = -1f;

    private void Initialize()
    {
        if (initialized)
            return;
        initialized = true;
        working = new MaterialPropertyBlock();
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.GetComponent<EnemyDebrisMesh>() != null)
                continue;
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material material = materials[i];
                if (material == null)
                    continue;
                bool palette = material.HasProperty("_ColorMap");
                string property = palette ? "_ColorMap" : material.HasProperty("_BaseColor") ? "_BaseColor" :
                    material.HasProperty("_Color") ? "_Color" : null;
                if (property == null)
                    continue;
                var slot = new MaterialSlot
                {
                    Renderer = renderer,
                    Index = i,
                    Property = Shader.PropertyToID(property),
                    OriginalOverrides = new MaterialPropertyBlock()
                };
                renderer.GetPropertyBlock(slot.OriginalOverrides, i);
                ReadEffectiveOverrides(renderer, i);
                if (palette)
                    slot.OriginalTexture = working.GetTexture(slot.Property) ?? material.GetTexture(slot.Property);
                else
                    slot.OriginalColor = working.HasColor(slot.Property) ? working.GetColor(slot.Property) : material.GetColor(slot.Property);
                if (palette && slot.OriginalTexture == null)
                    continue;
                slots.Add(slot);
                // Read back the palette during initialization, never on a lethal hit.
                if (palette)
                    PreparePalette(slot);
            }
        }
    }

    private void ReadEffectiveOverrides(Renderer renderer, int index)
    {
        working.Clear();
        renderer.GetPropertyBlock(working, index);
        if (working.isEmpty)
            renderer.GetPropertyBlock(working);
    }

    public void ApplyHealth(float healthFraction)
    {
        Initialize();
        float health = Mathf.Clamp01(healthFraction);
        if (Mathf.Approximately(health, lastHealth))
            return;
        lastHealth = health;
        float redness = 1f - health;
        foreach (MaterialSlot slot in slots)
        {
            if (slot.Renderer == null)
                continue;
            if (redness <= 0f)
            {
                slot.Renderer.SetPropertyBlock(slot.OriginalOverrides.isEmpty ? null : slot.OriginalOverrides, slot.Index);
                continue;
            }
            ReadEffectiveOverrides(slot.Renderer, slot.Index);
            if (slot.OriginalTexture != null)
            {
                PreparePalette(slot);
                for (int i = 0; i < slot.Pixels.Length; i++)
                {
                    Color original = slot.OriginalPixels[i];
                    Color red = new Color(damagedColor.r, damagedColor.g, damagedColor.b, original.a);
                    slot.Pixels[i] = Color.Lerp(original, red, redness);
                }
                slot.Palette.SetPixels(slot.Pixels);
                slot.Palette.Apply(false, false);
                working.SetTexture(slot.Property, slot.Palette);
            }
            else
            {
                Color red = new Color(damagedColor.r, damagedColor.g, damagedColor.b, slot.OriginalColor.a);
                working.SetColor(slot.Property, Color.Lerp(slot.OriginalColor, red, redness));
            }
            slot.Renderer.SetPropertyBlock(working, slot.Index);
        }
    }

    private void PreparePalette(MaterialSlot slot)
    {
        if (slot.Palette != null)
            return;
        Texture source = slot.OriginalTexture;
        slot.Palette = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false)
        {
            name = name + " Health Palette",
            hideFlags = HideFlags.DontSave,
            filterMode = source.filterMode,
            wrapMode = source.wrapMode
        };
        if (source is Texture2D readable && readable.isReadable)
        {
            slot.OriginalPixels = readable.GetPixels();
        }
        else
        {
            // Copy an unreadable palette once without changing its shared import settings.
            RenderTexture previous = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            RenderTexture temporary = RenderTexture.GetTemporary(source.width, source.height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(source, temporary);
                RenderTexture.active = temporary;
                slot.Palette.ReadPixels(new Rect(0f, 0f, source.width, source.height), 0, 0, false);
                slot.Palette.Apply(false, false);
                slot.OriginalPixels = slot.Palette.GetPixels();
            }
            finally
            {
                GL.sRGBWrite = previousSrgb;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(temporary);
            }
        }
        slot.Pixels = new Color[slot.OriginalPixels.Length];
    }

    private void OnDestroy()
    {
        foreach (MaterialSlot slot in slots)
            if (slot.Palette != null)
                Destroy(slot.Palette);
    }
}
