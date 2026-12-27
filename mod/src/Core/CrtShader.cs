// PZA's NarkOS: the CRT post pass's fragment (Meitou docs/modding.md "Post passes", the Picture stage: after the tone map, before the
// interface). PZA's own maths. Author: PZA. Licence: GPLv3 or later.
// The pass draws the whole terminal: the game picture dimmed behind, a bezel, the curved glass, and the text itself from a packed uniform array
// and the NarkOS font, so the barrel curve, the scanlines and the phosphor glow fall on the letters too (a UI window is drawn after every post
// pass and could not be curved). Game-free: the offline check compiles it through Meitou's own shader compiler.
namespace PZA.NarkOS.Core;

public static class CrtShader
{
    /// <summary>The uniforms the pass sets in Prepare (the game sets uImage, uViewport, uTime).</summary>
    public static readonly string[] OwnUniforms = ["uScreen", "uTube", "uLook", "uFx", "uDot", "uBack", "uHi", "uText[0]", "uPicOn", "uPic[0]"];

    /// <summary>The names uText[0] .. uText[n-1], made once (Prepare sets every one each frame).</summary>
    public static readonly string[] TextNames = Enumerable.Range(0, Screen.PackedVec4).Select(i => $"uText[{i}]").ToArray();

    /// <summary>The names uPic[0] .. uPic[n-1] (the picture, set when it changes).</summary>
    public static readonly string[] PicNames = Enumerable.Range(0, Picture.PackedVec4).Select(i => $"uPic[{i}]").ToArray();

    /// <summary>The pass's own uniform vec4s: Vulkan guarantees a 16 KB uniform buffer (1024 vec4s); the check holds the total under it.</summary>
    public const int OwnVec4 = Screen.PackedVec4 + Picture.PackedVec4 + 8;

    public static string Fragment() => Fragment(false);

    public static string Fragment(bool hasPostTexture) =>
        (hasPostTexture ? Head.Replace("uniform sampler2D uImage;", "uniform sampler2D uImage;\nuniform sampler2D uFb;") : Head)
        + Font.Glsl()
        + (hasPostTexture ? Body.Replace("// __POST_TEX_BRANCH__", PostTexBranch) : Body.Replace("// __POST_TEX_BRANCH__", ""));

    const string PostTexBranch = """
        if (uPicOn.x > 4.5 && ip.x >= FB_LEFT && ip.y >= FB_TOP && ip.x < FB_LEFT + FB_W * FB_SCALE && ip.y < FB_TOP + FB_H * FB_SCALE)
        {
            // High-res PostTexture RGBA8 framebuffer (Meitou 0.27.1+, PR #2120): crisp full-color or phosphor CRT
            colorFb = true;
            vec2 fuv = vec2((float(ip.x - FB_LEFT) + 0.5) / float(FB_W * FB_SCALE), (float(ip.y - FB_TOP) + 0.5) / float(FB_H * FB_SCALE));
            vec3 raw = texture(uFb, clamp(fuv, vec2(0.001), vec2(0.999))).rgb;
            if (uPicOn.y > 0.5)
            {
                float sub = mod(floor(gl_FragCoord.x), 3.0);
                vec3 grille = sub < 0.5 ? vec3(1.10, 0.90, 0.90) : sub < 1.5 ? vec3(0.90, 1.10, 0.90) : vec3(0.90, 0.90, 1.10);
                fbRgb = raw * mix(vec3(1.0), grille, 0.30 * uFx.w) * 1.12 * uFx.x;
                light = max(fbRgb.r, max(fbRgb.g, fbRgb.b));
            }
            else
            {
                float luma = dot(raw, vec3(0.299, 0.587, 0.114));
                fbRgb = phos * (luma * 1.25 * uFx.x);
                light = luma * uFx.x;
            }
        }
        else
""";

    static readonly string Head = $$"""
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uImage;
        uniform vec2 uViewport;
        uniform float uTime;
        uniform vec4 uScreen;   // xy tube centre (vUv), z tube half height (vUv), w tube aspect (width / height)
        uniform vec4 uTube;     // x line width 0..1, y open 0..1, z flash 0..1, w degauss wobble 0..1
        uniform vec4 uLook;     // rgb phosphor colour, a barrel curvature
        uniform vec4 uFx;       // x text 0..1, y rows flipped (1 = vUv y 0 is the top row), z backdrop dim 0..1, w scanline strength 0..1
        uniform vec4 uDot;      // x the warming dot 0..1 (before the line)
        uniform vec4 uBack;     // rgb the lit screen's own background (0 = a dark phosphor tube; the old-world blue console lights it), a its strength
        uniform vec4 uHi;       // rgb the bright ink's colour (headings, [ OK ]: green on the blue console, a whiter phosphor on a tube)
        uniform vec4 uText[{{Screen.PackedVec4}}];
        uniform vec4 uPicOn;    // x: 0 text, 1 3-tone pic, 2 mono FB, 3 color FB, 4 live CCTV uImage (y grade 0..2, z static 0..1)
        uniform vec4 uPic[{{Picture.PackedVec4}}];   // picture (12x 2-bit/float) or framebuffer (6x 4-bit/float)
        const int PIC_W = {{Picture.Width}};
        const int PIC_H = {{Picture.Height}};
        const int PIC_LEFT = {{Picture.Left}};
        const int PIC_TOP = {{Picture.Top}};
        const int FB_W = {{FrameBuffer.Width}};
        const int FB_H = {{FrameBuffer.Height}};
        const int FB_LEFT = {{FrameBuffer.Left}};
        const int FB_TOP = {{FrameBuffer.Top}};
        const int FB_SCALE = {{FrameBuffer.Scale}};
        const int COLS = {{Screen.Cols}};
        const int ROWS = {{Screen.Rows}};
        const int FIRST = {{Font.First}};
        const int LAST = {{Font.Last}};

        """;

    const string Body = """

        // the cell code and ink of cell i (two cells a float, 10 bits each: code 0-7, ink 8-9)
        int cellAt(int col, int row)
        {
            if (col < 0 || col >= COLS || row < 0 || row >= ROWS) return 32;
            int i = row * COLS + col;
            int f = i >> 1;
            vec4 q = uText[f >> 2];
            int c = f & 3;
            float v = c == 0 ? q.x : c == 1 ? q.y : c == 2 ? q.z : q.w;
            int bits = int(v + 0.5);
            return (i & 1) == 0 ? (bits & 1023) : ((bits >> 10) & 1023);
        }

        bool glyphLit(int code, int gx, int gy)
        {
            if (gx < 0 || gx > 4 || gy < 0 || gy > 7) return false;
            if (code < FIRST || code > LAST) code = 63;
            uint w = FONT[2 * (code - FIRST) + (gy >> 2)];
            return ((w >> uint(5 * (gy & 3))) & (1u << uint(4 - gx))) != 0u;
        }

        // a picture pixel (q inside the picture): Off 0, Dim 0.45 (the dim ink's light), Lit 1
        float picPixel(ivec2 q)
        {
            int i = q.y * PIC_W + q.x;
            int f = i / 12;
            vec4 v4 = uPic[f >> 2];
            int c = f & 3;
            float v = c == 0 ? v4.x : c == 1 ? v4.y : c == 2 ? v4.z : v4.w;
            int t = (int(v + 0.25) >> (2 * (i - f * 12))) & 3;   // + 0.5 rounds odd values near 2^24 up: Picture.Unpack
            return t == 0 ? 0.0 : t == 1 ? 0.45 : 1.0;
        }

        // 16-color Kenshi-PSX palette: 0 void, 1..4 rust/ochre/sand, 5..8 slate/steel, 9..11 AI Core cyan, 12..14 Spider crimson, 15 white
        const vec3 PAL16[16] = vec3[16](
            vec3(0.02, 0.02, 0.03),
            vec3(0.24, 0.13, 0.08), vec3(0.46, 0.27, 0.15), vec3(0.70, 0.48, 0.27), vec3(0.88, 0.74, 0.50),
            vec3(0.14, 0.17, 0.20), vec3(0.29, 0.35, 0.40), vec3(0.50, 0.57, 0.63), vec3(0.76, 0.82, 0.86),
            vec3(0.08, 0.45, 0.52), vec3(0.20, 0.85, 0.92), vec3(0.75, 1.15, 1.20),
            vec3(0.45, 0.08, 0.08), vec3(0.92, 0.18, 0.14), vec3(1.20, 0.62, 0.22),
            vec3(1.15, 1.15, 1.12)
        );

        // raw 4-bit framebuffer index (0..15) at q inside 160 x 115
        int fbIndex(ivec2 q)
        {
            int i = q.y * FB_W + q.x;
            int f = i / 6;
            vec4 v4 = uPic[f >> 2];
            int c = f & 3;
            float v = c == 0 ? v4.x : c == 1 ? v4.y : c == 2 ? v4.z : v4.w;
            return (int(v + 0.25) >> (4 * (i - f * 6))) & 15;
        }

        // a framebuffer pixel (q inside 160 x 115): 16 phosphor shades 0..15 (six 4-bit pixels a float)
        float fbPixel(ivec2 q)
        {
            int s = fbIndex(q);
            return (float(s) / 15.0) * (s >= 14 ? 1.35 : 1.05);
        }

        // light of one text pixel (the 6 x 10 cell grid of the 60 x 25 screen: 360 x 250): 0 dark, ~0.5 dim, 1 lit, ~1.6 bright
        float textPixel(ivec2 p)
        {
            if (uPicOn.x > 1.5)
            {
                ivec2 q = (p - ivec2(FB_LEFT, FB_TOP)) / FB_SCALE;
                if (p.x >= FB_LEFT && p.y >= FB_TOP && q.x >= 0 && q.y >= 0 && q.x < FB_W && q.y < FB_H) return fbPixel(q);
            }
            else if (uPicOn.x > 0.5)
            {
                ivec2 q = p - ivec2(PIC_LEFT, PIC_TOP);
                if (q.x >= 0 && q.y >= 0 && q.x < PIC_W && q.y < PIC_H) return picPixel(q);
            }
            int col = p.x / 6, row = p.y / 10;
            if (p.x < 0 || p.y < 0 || col >= COLS || row >= ROWS) return 0.0;
            int cell = cellAt(col, row);
            int code = cell & 255, ink = (cell >> 8) & 3;
            bool lit = glyphLit(code, p.x - col * 6, p.y - row * 10 - 1);
            if (ink == 3) lit = !lit;                       // inverse: the cell lit, the glyph dark
            if (!lit) return 0.0;
            return ink == 1 ? 1.55 : ink == 2 ? 0.45 : ink == 3 ? 1.01 : 1.0;
        }

        float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }

        float roundedBox(vec2 p, vec2 halfSize, float r)
        {
            vec2 q = abs(p) - halfSize + vec2(r);
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        void main()
        {
            vec3 game = texture(uImage, vUv).rgb;
            float aspect = uViewport.x / max(uViewport.y, 1.0);
            // tube space: (0,0) the centre, y -1..1 over the tube's height, x -aspect..aspect over its width
            vec2 d = vec2((vUv.x - uScreen.x) * aspect, vUv.y - uScreen.y) / max(uScreen.z, 1e-4);
            if (uFx.y > 0.5) d.y = -d.y;                                // rows top-down (Metal): keep y up in tube space
            float ta = uScreen.w;
            // the room behind: the game dimmed and a little cooler, so the eye goes to the tube
            vec3 back = game * (1.0 - 0.82 * uFx.z);
            back = mix(back, vec3(dot(back, vec3(0.299, 0.587, 0.114))), 0.5 * uFx.z);

            // the bezel: a rounded frame of dark sand-coloured metal round the glass, shaded by a light from the top left
            float glassBox = roundedBox(d, vec2(ta, 1.0), 0.10);
            float bezelBox = roundedBox(d, vec2(ta + 0.13, 1.13), 0.16);
            if (bezelBox > 0.0)
            {
                if (uPicOn.x > 3.5 && uPicOn.x < 4.5)
                {
                    // CCTV blackout hood: hide the moved scene camera outside the bezel so only the CRT glass shows the remote feed
                    float rim = smoothstep(0.45, 0.0, bezelBox);
                    vec3 hood = vec3(0.010, 0.013, 0.012) + uLook.rgb * (0.035 * rim * rim);
                    fragColour = vec4(hood, 1.0);
                    return;
                }
                float shadow = smoothstep(0.12, 0.0, bezelBox) * 0.6;
                fragColour = vec4(back * (1.0 - shadow * uFx.z), 1.0);
                return;
            }
            if (glassBox > 0.0)
            {
                float edge = clamp(glassBox / 0.13, 0.0, 1.0);
                vec2 n = normalize(d + vec2(1e-5));
                float light = 0.55 + 0.35 * dot(n, normalize(vec2(-0.6, 0.8))) * (1.0 - edge);
                vec3 metal = vec3(0.20, 0.17, 0.13) * light;
                metal *= 0.85 + 0.15 * hash(floor(d * 220.0));                       // grit
                metal += vec3(0.05, 0.04, 0.03) * smoothstep(0.02, 0.0, abs(bezelBox + 0.012));   // the outer lip
                metal *= mix(0.55, 1.0, smoothstep(0.0, 0.035, glassBox));          // the inner shadow at the glass
                fragColour = vec4(metal, 1.0);
                return;
            }

            // the glass: barrel curve (k = uLook.a), so the picture bulges like a real tube's face
            vec2 g = d / vec2(ta, 1.0);                                 // -1..1 both ways
            float k = uLook.a;
            vec2 c = g * (1.0 + k * dot(g, g));
            c /= 1.0 + k * 0.5;                                         // the middle of each edge stays near the glass's edge; corners round off
            // the degauss wobble: a fading sideways ripple
            c.x += uTube.w * 0.035 * sin(c.y * 23.0 + uTime * 31.0);
            vec3 phos = uLook.rgb;
            vec3 glass = vec3(0.020, 0.026, 0.022);                     // the dark glass when nothing lights it
            // a faint reflection of the room: a soft highlight top-left
            float refl = 0.045 * smoothstep(0.9, 0.0, length(g - vec2(-0.55, 0.6))) + 0.012 * (1.0 - length(g) * 0.5);
            float lineW = uTube.x, open = uTube.y, flash = uTube.z;
            vec3 col = glass;

            // the power-on: a dot, a line that grows across, the picture opening from it
            float py = 2.0 / max(uViewport.y * uScreen.z, 1.0);       // one screen pixel in tube y
            if (open <= 0.0)
            {
                float r = length(vec2(c.x * ta, c.y));
                col += vec3(0.9, 1.0, 0.95) * uDot.x * (exp(-r * r / (py * py * 9.0)) + 0.25 * exp(-r * r / (py * py * 120.0)));
                float lineCore = exp(-c.y * c.y / (py * py * 2.5));
                float lineGlow = exp(-c.y * c.y / (py * py * 60.0)) * 0.35;
                float along = smoothstep(lineW, lineW - 0.04, abs(c.x));
                col += vec3(0.95, 1.0, 0.97) * (lineCore + lineGlow) * along;
                fragColour = vec4(col + vec3(refl), 1.0);
                return;
            }

            float inside = smoothstep(open, open - py * 2.0, abs(c.y));
            float edgeLine = exp(-pow((abs(c.y) - open) / (py * 1.5), 2.0)) * (1.0 - open * 0.8);

            // the text area: margins wide enough that the barrel curve keeps the outer columns on the glass (the user's 2026-12-05 clip:
            // at 4 % the last five columns fell off the right edge)
            vec2 t = (c * vec2(1.0, -1.0) * 0.5 + 0.5);               // 0..1, y 0 the top row
            const vec2 MARGIN = vec2(0.085, 0.055);   // CrtMap.MarginX / MarginY: keep in step (clicks)
            t = (t - MARGIN) / (1.0 - 2.0 * MARGIN);
            vec2 tp = t * vec2(float(COLS * 6), float(ROWS * 10));    // text pixels
            float light = 0.0, bright = 0.0, inverse = 0.0;
            bool colorFb = false;
            vec3 fbRgb = vec3(0.0);
            if (t.x > -0.01 && t.x < 1.01 && t.y > -0.01 && t.y < 1.01)
            {
                ivec2 ip = ivec2(floor(tp));
                vec2 fp = fract(tp) - 0.5;
                // __POST_TEX_BRANCH__
                if (uPicOn.x > 3.5 && uPicOn.x < 4.5 && ip.x >= FB_LEFT && ip.y >= FB_TOP && ip.x < FB_LEFT + FB_W * FB_SCALE && ip.y < FB_TOP + FB_H * FB_SCALE)
                {
                    // Live CCTV security feed: sample Kenshi's live 3D scene (uImage) inside the curved CRT glass
                    colorFb = true;
                    vec2 fuv = vec2(float(ip.x - FB_LEFT) / float(FB_W * FB_SCALE), float(ip.y - FB_TOP) / float(FB_H * FB_SCALE));
                    float syncJit = (hash(vec2(floor(fuv.y * 120.0), floor(uTime * 18.0))) - 0.5) * (0.002 + 0.025 * uPicOn.z);
                    vec2 camUv = vec2(0.14 + fuv.x * 0.72 + syncJit, uFx.y > 0.5 ? (0.06 + fuv.y * 0.76) : (0.94 - fuv.y * 0.76));
                    vec3 rawRgb = texture(uImage, clamp(camUv, vec2(0.01), vec2(0.99))).rgb;
                    float luma = dot(rawRgb, vec3(0.299, 0.587, 0.114));
                    float contrast = clamp((luma - 0.06) * 1.32, 0.0, 1.25);
                    vec3 graded;
                    if (uPicOn.y >= 2.5)
                    {
                        // 3 = WHOT (White-Hot FLIR), 4 = BHOT (Black-Hot FLIR)
                        // Compress ambient terrain/sky into cool background range so warm bodies & engines pop cleanly!
                        float ambient = 0.09 + clamp(luma, 0.0, 1.0) * 0.28;
                        // Incandescent explosions/fire flashes (super-bright warm pixels) also register hot
                        float flashHot = smoothstep(0.84, 1.0, max(rawRgb.r, max(rawRgb.g, rawRgb.b))) * 0.72;
                        float heat = flashHot;
                        int hCount = int(clamp(uPicOn.w + 0.5, 0.0, 48.0));
                        for (int hi = 0; hi < 48; hi++)
                        {
                            if (hi >= hCount) break;
                            vec4 ha = uPic[hi];       // xy = camUv, zw = radU, radV
                            vec4 hb = uPic[48 + hi];  // x = temp, y = shape (1=humanoid), z = distNorm, w = coreOnly (1=Skeleton)
                            vec2 d = (camUv - ha.xy) / max(ha.zw, vec2(0.002));
                            float r2 = dot(d, d);
                            if (r2 > 2.25) continue;
                            float body;
                            if (hb.w > 0.5)
                            {
                                // Skeleton: faint cool silhouette + concentrated warm CPU/reactor chest core
                                float shell = exp(-r2 * 1.9) * 0.22;
                                vec2 dc = (camUv - (ha.xy + vec2(0.0, ha.w * 0.15))) / max(ha.zw * 0.42, vec2(0.0015));
                                float core = exp(-dot(dc, dc) * 2.4) * 0.78;
                                body = (shell + core) * hb.x;
                            }
                            else if (hb.y > 0.5)
                            {
                                // Warm organic humanoid: crisp torso + hotter head/chest core
                                float torso = smoothstep(1.35, 0.12, sqrt(r2));
                                float core = exp(-r2 * 2.2) * 0.35;
                                body = (torso * 0.78 + core) * hb.x;
                            }
                            else
                            {
                                // Prone body, animal, vehicle engine, or blast bloom
                                body = exp(-r2 * 1.65) * hb.x;
                            }
                            // Subtle distance atmospheric attenuation
                            body *= mix(1.0, 0.72, hb.z);
                            heat = max(heat, body);
                        }
                        float therm = clamp(ambient + heat, 0.0, 1.0);
                        // BHOT (grade 4) inverts polarity: hottest = jet black, coolest = bright silver-white
                        float pol = uPicOn.y >= 3.5 ? (1.0 - therm) : therm;
                        // Subtle military FLIR phosphor tint (cool slate shadows -> crisp white-hot highlights)
                        graded = mix(vec3(0.04, 0.06, 0.08), vec3(0.98, 0.99, 1.0), smoothstep(0.02, 0.96, pol));
                    }
                    else
                    {
                        graded = uPicOn.y < 0.5
                            ? vec3(0.18, 1.05, 0.36) * contrast                                   // 0: Night-vision green phosphor
                            : uPicOn.y < 1.5
                                ? vec3(0.90, 0.94, 0.96) * contrast                               // 1: Crisp B&W security CCTV
                                : mix(vec3(contrast), rawRgb * 1.15, 0.65);                       // 2: Washed retro color CCTV
                    }
                    float snow = hash(floor(fuv * vec2(180.0, 120.0)) + floor(uTime * 30.0));
                    graded = mix(graded, vec3(snow), clamp(0.06 + uPicOn.z * 0.88, 0.0, 0.96));
                    fbRgb = graded * uFx.x;
                    light = max(graded.r, max(graded.g, graded.b)) * uFx.x;
                }
                else if (uPicOn.x > 2.5 && uPicOn.x < 3.5 && ip.x >= FB_LEFT && ip.y >= FB_TOP)
                {
                    ivec2 q = (ip - ivec2(FB_LEFT, FB_TOP)) / FB_SCALE;
                    if (q.x >= 0 && q.y >= 0 && q.x < FB_W && q.y < FB_H)
                    {
                        colorFb = true;
                        vec3 c0 = PAL16[fbIndex(q)];
                        // soft neighbour bloom + RGB aperture-grille shadow mask
                        vec3 blur = (PAL16[fbIndex(clamp(q + ivec2(1, 0), ivec2(0), ivec2(FB_W - 1, FB_H - 1)))]
                                   + PAL16[fbIndex(clamp(q + ivec2(-1, 0), ivec2(0), ivec2(FB_W - 1, FB_H - 1)))]
                                   + PAL16[fbIndex(clamp(q + ivec2(0, 1), ivec2(0), ivec2(FB_W - 1, FB_H - 1)))]
                                   + PAL16[fbIndex(clamp(q + ivec2(0, -1), ivec2(0), ivec2(FB_W - 1, FB_H - 1)))]) * 0.25;
                        vec3 rgb = c0 * 0.88 + blur * 0.20;
                        float sub = mod(floor(gl_FragCoord.x), 3.0);
                        vec3 mask = sub < 0.5 ? vec3(1.12, 0.90, 0.90) : sub < 1.5 ? vec3(0.90, 1.12, 0.90) : vec3(0.90, 0.90, 1.12);
                        fbRgb = rgb * mask * uFx.x;
                        light = max(rgb.r, max(rgb.g, rgb.b)) * uFx.x;
                    }
                }
                if (!colorFb)
                {
                    // the lit pixel itself, as a soft phosphor dot, and its neighbours' glow
                    float raw = textPixel(ip);
                    bright = raw > 1.2 ? 1.0 : 0.0;
                    inverse = abs(raw - 1.01) < 0.001 ? 1.0 : 0.0;
                    float self = raw * (1.0 - 0.5 * dot(fp, fp));
                    float glow = 0.0;
                    for (int oy = -1; oy <= 1; oy++)
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            if (ox == 0 && oy == 0) continue;
                            vec2 o = vec2(float(ox), float(oy)) - fp;
                            glow += textPixel(ip + ivec2(ox, oy)) * exp(-dot(o, o) * 1.6);
                        }
                    light = (self + 0.22 * glow) * uFx.x;
                }
            }
            // scanlines: dark gaps between the text pixel rows, a little wider when bright
            float scan = 0.5 + 0.5 * cos(fract(tp.y) * 6.2832);
            float scanMul = mix(1.0, 0.55 + 0.45 * scan, uFx.w);
            light *= scanMul;
            // the slow rolling refresh band and the flicker
            float band = 0.06 * smoothstep(0.08, 0.0, abs(fract(t.y * 0.5 - uTime * 0.11) - 0.5));
            float flicker = 1.0 - 0.035 * hash(vec2(floor(uTime * 24.0), 3.0));
            // ink colour: color CRT uses its RGB palette + shadow mask; otherwise monochrome phosphor
            vec3 ink = mix(phos, uHi.rgb, bright);
            ink = mix(ink, vec3(0.92, 0.94, 0.96) * (uBack.a > 0.0 ? 1.0 : 0.0) + phos * (uBack.a > 0.0 ? 0.0 : 1.0), inverse);
            vec3 lit = colorFb ? (fbRgb * scanMul * flicker) : (ink * light * flicker);
            // the lit background (old-world blue): drawn where no letter is, scanlined and vignetted like the text
            float textArea = step(-0.01, t.x) * step(t.x, 1.01) * step(-0.01, t.y) * step(t.y, 1.01);
            if (!colorFb) lit += uBack.rgb * uBack.a * uFx.x * (1.0 - min(light, 1.0) * 0.85) * mix(0.75, 1.0, textArea);
            lit += (colorFb ? vec3(0.02) : phos * 0.03) * (0.6 + 0.4 * hash(tp + floor(uTime * 30.0)));   // faint CRT noise
            lit += (colorFb ? vec3(0.05) : phos) * band;
            // a dark border on the curved edge (the tube's vignette)
            float vig = smoothstep(1.06, 0.72, max(abs(c.x), abs(c.y)));
            col = glass + lit * vig * inside;
            col += vec3(0.95, 1.0, 0.97) * edgeLine;
            col = mix(col, vec3(0.92, 1.0, 0.95), flash * 0.85 * inside);
            col += vec3(refl);
            fragColour = vec4(col, 1.0);
        }
        """;
}
