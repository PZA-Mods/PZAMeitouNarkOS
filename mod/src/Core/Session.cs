// PZA's NarkOS: interactive programs, game-free. Author: PZA. Licence: GPLv3 or later.
// The user, 2026-12-05 (ASHLANDS TRAIL): a program that keeps running between lines. 'trail' opens a session: the prompt becomes its own
// ("trail> "), every line typed goes to the program, its state stays alive between lines, and 'q' (or 'quit') leaves. The shell never trusts
// it: output is capped per turn, a fault or a throw ends the session with one error line, power-off and reboot end it, and a click on the
// glass runs nothing while it is open.
namespace PZA.NarkOS.Core;

public interface IShellSession
{
    /// <summary>The prompt while the session is open (the shell cuts it to Shell.MaxSessionPrompt characters).</summary>
    string Prompt { get; }

    /// <summary>The first lines, once, when the program starts.</summary>
    IEnumerable<Line> Start();

    /// <summary>One typed line (already cut to Shell.MaxInput); the lines the program printed for it.</summary>
    IEnumerable<Line> Input(string line);

    /// <summary>True when the program is finished (a one-shot program after Start, or a game that has ended or quit).</summary>
    bool Done { get; }

    /// <summary>The shell is leaving (q, power-off, a fault): let go of whatever the session holds. Must not throw.</summary>
    void Close();
}

/// <summary>A real-time interactive session (e.g. the PSX 3D engine): ticked every frame, receives instant single-key impulses, and draws into a
/// 16-shade FrameBuffer rendered directly by CrtShader.</summary>
public interface IRealtimeSession : IShellSession
{
    /// <summary>The 160 x 115 phosphor framebuffer (fallback for older Meitou), or null when not drawing.</summary>
    FrameBuffer? Frame { get; }

    /// <summary>Optional high-res RGBA8 framebuffer for Meitou PostTexture (0.27.1+), or null to use Frame.</summary>
    RgbaBuffer? RgbaFrame => null;

    /// <summary>One-line HUD shown on row 24 below the 3D viewport.</summary>
    string HudLine { get; }

    /// <summary>Advance simulation and render into Frame (called every frame while the terminal is on).</summary>
    void Tick(double dt);

    /// <summary>Instant single-character key impulse (consumed immediately without Enter). Return true to exit the session.</summary>
    bool OnKey(char key);

    /// <summary>Left-click on the CRT glass (nx, ny in -1..1). Optional.</summary>
    void OnMouseClick(float nx, float ny) { }

    /// <summary>Mouse movement across the CRT glass (dx, dy in normalized glass units). Optional.</summary>
    void OnMouseMove(float dx, float dy, bool dragging) { }

    /// <summary>Live CCTV mode: when true, CrtShader samples uImage directly inside the curved CRT viewport.</summary>
    bool IsCctv => false;
    int CctvGrade => 0;
    float CctvStatic => 0f;
    string? TopBar => null;
    /// <summary>When true, expands the CRT viewport to large full-screen arcade scale (~85% screen height) for readability.</summary>
    bool LargeScreen => false;
}
