using System;
using System.IO;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Tizen.NUI.Scene3D;

// Hardware-accelerated 3D glTF 2.0 PBR glass prism sculpture hosted in Tizen.NUI.Scene3D.
// Fails silently if Scene3D is unavailable on a firmware variant, and pauses its 3D orbit
// animation whenever Quiet Home is not visibly resumed.
internal sealed class Scene3DPrism : IDisposable
{
    SceneView sceneView;
    Model model;
    Light keyLight, rimLight;
    Animation orbitAnimation;
    bool active, disposed;

    public View View => sceneView;

    public Scene3DPrism(string glbPath, int x, int y, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(glbPath) || !File.Exists(glbPath))
            return;
        try
        {
            sceneView = new SceneView
            {
                Position2D = new Position2D(x, y),
                Size2D = new Size2D(width, height),
                BackgroundColor = new Color(0f, 0f, 0f, 0f),
                UseFramebuffer = true,
                FramebufferMultiSamplingLevel = 2,
                PivotPoint = PivotPoint.Center,
                ParentOrigin = ParentOrigin.TopLeft
            };

            keyLight = new Light
            {
                Color = new Color(0.72f, 0.84f, 1f, 1f),
                Position = new Position(2.4f, -2.0f, 3.2f)
            };
            sceneView.Add(keyLight);

            rimLight = new Light
            {
                Color = new Color(0.65f, 0.50f, 1f, 1f),
                Position = new Position(-2.6f, 1.8f, 2.0f)
            };
            sceneView.Add(rimLight);

            model = new Model(glbPath)
            {
                Size = new Size(1.35f, 1.35f, 1.35f),
                Position = new Position(0f, 0f, 0f),
                PivotPoint = PivotPoint.Center,
                ParentOrigin = ParentOrigin.Center,
                PositionUsesPivotPoint = true
            };
            model.ResourcesLoaded += OnModelReady;
            sceneView.Add(model);
        }
        catch
        {
            Dispose();
        }
    }

    void OnModelReady(object sender, EventArgs e)
    {
        if (disposed || model == null)
            return;
        try
        {
            if (model.GetAnimationCount() > 0)
            {
                orbitAnimation = model.GetAnimation(0);
                if (orbitAnimation != null)
                {
                    orbitAnimation.Looping = true;
                    if (active)
                        orbitAnimation.Play();
                }
            }
        }
        catch { }
    }

    public void SetTint(MaterialPalette palette)
    {
        if (disposed || palette == null)
            return;
        try
        {
            if (keyLight != null)
                keyLight.Color = palette.Primary;
            if (rimLight != null)
                rimLight.Color = palette.Seed;
        }
        catch { }
    }

    public void SetActive(bool value)
    {
        if (disposed)
            return;
        active = value;
        try
        {
            if (orbitAnimation == null)
                return;
            if (active)
                orbitAnimation.Play();
            else
                orbitAnimation.Pause();
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try { orbitAnimation?.Stop(); orbitAnimation?.Dispose(); } catch { }
        try { model?.Dispose(); } catch { }
        try { keyLight?.Dispose(); } catch { }
        try { rimLight?.Dispose(); } catch { }
        try { sceneView?.Dispose(); } catch { }
        orbitAnimation = null;
        model = null;
        keyLight = null;
        rimLight = null;
        sceneView = null;
    }
}
