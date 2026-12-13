namespace BWCK.Rendering;

/// <summary>GLSL 3.30 core sources. Kept in one place so the whole lighting model is readable at a glance.</summary>
internal static class Shaders
{
    public const int MaxLights = 32;

    public const string LitVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        uniform mat4 uModel;
        uniform mat4 uNormalMatrix;
        uniform mat4 uView;
        uniform mat4 uProj;
        uniform mat4 uLightVP;
        out vec3 vWorldPos;
        out vec3 vNormal;
        out vec2 vUv;
        out vec4 vLightPos;
        void main() {
            vec4 wp = uModel * vec4(aPos, 1.0);
            vWorldPos = wp.xyz;
            vNormal = mat3(uNormalMatrix) * aNormal;
            vUv = aUv;
            vLightPos = uLightVP * wp;
            gl_Position = uProj * uView * wp;
        }
        """;

    public const string LitFragment = """
        #version 330 core
        in vec3 vWorldPos;
        in vec3 vNormal;
        in vec2 vUv;
        in vec4 vLightPos;
        out vec4 FragColor;

        uniform vec4 uBaseColor;      // linear rgb + alpha
        uniform int uAlphaMode;       // 0 opaque, 1 mask, 2 blend
        uniform float uAlphaCutoff;
        uniform sampler2D uTex;
        uniform bool uUseTex;
        uniform bool uDevGrid;
        uniform vec3 uEmissive;
        uniform bool uUnlit;

        uniform bool uSunEnabled;
        uniform vec3 uSunDir;         // direction light travels
        uniform vec3 uSunColor;       // linear * intensity
        uniform vec3 uSkyAmbient;     // hemisphere top
        uniform vec3 uGroundAmbient;  // hemisphere bottom

        uniform int uLightCount;
        uniform vec4 uLightPosRange[32];  // xyz pos, w range
        uniform vec4 uLightColor[32];     // rgb color*intensity, w type (0 point, 1 spot, 2 directional)
        uniform vec4 uLightDir[32];       // xyz dir, w cos(outer)
        uniform float uLightCosInner[32];

        uniform vec3 uCamPos;
        uniform int uFogMode;             // 0 off, 1 linear, 2 exp
        uniform vec3 uFogColor;
        uniform vec3 uFogParams;          // start, end, density
        uniform float uExposure;

        uniform vec3 uTint;
        uniform float uTintAmount;

        uniform bool uShadows;
        uniform sampler2DShadow uShadowMap;
        uniform float uShadowTexel;

        float sunShadow(vec3 n) {
            if (!uShadows) return 1.0;
            vec3 p = vLightPos.xyz / vLightPos.w * 0.5 + 0.5;
            if (p.x < 0.0 || p.x > 1.0 || p.y < 0.0 || p.y > 1.0 || p.z > 1.0) return 1.0;
            float bias = max(0.0015 * (1.0 - dot(n, -uSunDir)), 0.0004);
            float s = 0.0;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    s += texture(uShadowMap, vec3(p.xy + vec2(x, y) * uShadowTexel, p.z - bias));
            return s / 9.0;
        }

        void main() {
            vec4 albedo = uBaseColor;
            if (uUseTex) {
                vec4 t = texture(uTex, vUv);
                albedo *= vec4(pow(t.rgb, vec3(2.2)), t.a);   // textures are sRGB
            }
            // glTF alpha modes: 0 opaque (alpha ignored), 1 mask (cut out below the cutoff), 2 blend.
            if (uAlphaMode == 1) { if (albedo.a < uAlphaCutoff) discard; albedo.a = 1.0; }
            else if (uAlphaMode == 0) albedo.a = 1.0;
            if (uDevGrid) {
                float checker = mod(floor(vUv.x) + floor(vUv.y), 2.0);
                albedo.rgb *= mix(0.82, 1.0, checker);
                vec2 g = abs(fract(vUv * 4.0 - 0.5) - 0.5) / max(fwidth(vUv * 4.0), vec2(1e-4));
                float minor = 1.0 - min(min(g.x, g.y), 1.0);
                vec2 G = abs(fract(vUv - 0.5) - 0.5) / max(fwidth(vUv), vec2(1e-4));
                float major = 1.0 - min(min(G.x, G.y), 1.0);
                albedo.rgb *= 1.0 - 0.10 * minor - 0.25 * major;
            }
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing) n = -n;

            vec3 color;
            if (uUnlit) {
                color = albedo.rgb * (0.55 + 0.45 * abs(dot(n, normalize(vec3(0.3, 0.8, 0.5)))));
            } else {
                vec3 light = mix(uGroundAmbient, uSkyAmbient, n.y * 0.5 + 0.5);
                if (uSunEnabled) {
                    float ndl = max(dot(n, -uSunDir), 0.0);
                    if (ndl > 0.0) light += uSunColor * ndl * sunShadow(n);
                }
                for (int i = 0; i < uLightCount; i++) {
                    vec4 pr = uLightPosRange[i];
                    vec4 lc = uLightColor[i];
                    vec3 L;
                    float att = 1.0;
                    if (lc.w > 1.5) {
                        L = -uLightDir[i].xyz;
                    } else {
                        vec3 d = pr.xyz - vWorldPos;
                        float dist = length(d);
                        L = d / max(dist, 1e-4);
                        float x = clamp(1.0 - pow(dist / pr.w, 4.0), 0.0, 1.0);
                        att = x * x / (1.0 + dist * dist * 0.25);
                        if (lc.w > 0.5) {
                            float c = dot(-L, uLightDir[i].xyz);
                            att *= smoothstep(uLightDir[i].w, uLightCosInner[i], c);
                        }
                    }
                    light += lc.rgb * max(dot(n, L), 0.0) * att;
                }
                color = albedo.rgb * light;
            }
            color += uEmissive;
            color = mix(color, uTint, uTintAmount);

            if (uFogMode > 0) {
                float dist = length(vWorldPos - uCamPos);
                float f = uFogMode == 1
                    ? clamp((dist - uFogParams.x) / max(uFogParams.y - uFogParams.x, 0.001), 0.0, 1.0)
                    : 1.0 - exp(-dist * uFogParams.z);
                color = mix(color, uFogColor, f);
            }
            color *= uExposure;
            color = color / (1.0 + max(color - 1.0, 0.0) * 0.5);  // soft shoulder for overbright lights
            FragColor = vec4(pow(clamp(color, 0.0, 1.0), vec3(1.0 / 2.2)), albedo.a);
        }
        """;

    public const string DepthVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 2) in vec2 aUv;
        uniform mat4 uModel;
        uniform mat4 uLightVP;
        out vec2 vUv;
        void main() { vUv = aUv; gl_Position = uLightVP * uModel * vec4(aPos, 1.0); }
        """;

    public const string DepthFragment = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uTex;
        uniform float uAlphaCutoff;   // > 0: masked material, cut out like the lit pass
        void main() { if (uAlphaCutoff > 0.0 && texture(uTex, vUv).a < uAlphaCutoff) discard; }
        """;

    /// <summary>Flat colored lines/triangles (grid, gizmos, wireframes, icons).</summary>
    public const string ColorVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uModel;
        uniform mat4 uView;
        uniform mat4 uProj;
        out vec4 vColor;
        void main() {
            vColor = aColor;
            gl_Position = uProj * uView * uModel * vec4(aPos, 1.0);
        }
        """;

    public const string ColorFragment = """
        #version 330 core
        in vec4 vColor;
        uniform vec4 uColorMul;
        out vec4 FragColor;
        void main() { FragColor = vColor * uColorMul; }
        """;

    /// <summary>Mesh drawn as flat color (wireframe / 2D views), using the lit vertex layout.</summary>
    public const string FlatVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        uniform mat4 uModel;
        uniform mat4 uView;
        uniform mat4 uProj;
        void main() { gl_Position = uProj * uView * uModel * vec4(aPos, 1.0); }
        """;

    public const string FlatFragment = """
        #version 330 core
        uniform vec4 uColor;
        out vec4 FragColor;
        void main() { FragColor = uColor; }
        """;

    public const string SkyVertex = """
        #version 330 core
        out vec2 vNdc;
        void main() {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0;
            vNdc = p;
            gl_Position = vec4(p, 0.9999, 1.0);
        }
        """;

    public const string SkyFragment = """
        #version 330 core
        in vec2 vNdc;
        out vec4 FragColor;
        uniform mat4 uInvViewProj;
        uniform vec3 uCamPos;
        uniform vec3 uTop;
        uniform vec3 uHorizon;
        uniform vec3 uGround;
        uniform vec3 uSunDir;
        uniform vec3 uSunColor;
        uniform bool uSunEnabled;
        uniform int uMode;            // 0 gradient, 1 solid, 2 panorama
        uniform sampler2D uPanorama;
        uniform bool uHasPanorama;
        uniform float uExposure;
        void main() {
            vec4 far = uInvViewProj * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(far.xyz / far.w - uCamPos);
            vec3 c;
            if (uMode == 2 && uHasPanorama) {
                float u = atan(dir.x, -dir.z) / 6.2831853 + 0.5;
                float v = acos(clamp(dir.y, -1.0, 1.0)) / 3.1415926;
                c = pow(texture(uPanorama, vec2(u, v)).rgb, vec3(2.2));
            } else if (uMode == 1) {
                c = uTop;
            } else {
                float t = dir.y;
                c = t > 0.0 ? mix(uHorizon, uTop, pow(t, 0.6)) : mix(uHorizon, uGround, pow(min(-t * 4.0, 1.0), 0.5));
            }
            if (uSunEnabled && uMode != 2) {
                float s = dot(dir, -uSunDir);
                c += uSunColor * (smoothstep(0.9990, 0.9996, s) * 4.0 + pow(max(s, 0.0), 64.0) * 0.25);
            }
            c *= uExposure;
            FragColor = vec4(pow(clamp(c, 0.0, 1.0), vec3(1.0 / 2.2)), 1.0);
        }
        """;
}
