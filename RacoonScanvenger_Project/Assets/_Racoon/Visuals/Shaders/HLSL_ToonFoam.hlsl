// Espuma cartoon (nodos Custom Function de SG_VFX_ToonFoam): variante del humo cartoon (HLSL_ToonSmoke) para el
// muro del extintor. Mismas entradas y mismos datos por partícula (ver HLSL_ToonSmoke: UV0 = (orden, radio,
// center.x, center.y), UV1 = (center.z, agePercent, stableRandom.x, size)); cambia el aspecto:
//  - Las bolas no suben ni hierven: TIEMBLAN como gelatina (cada burbuja late a su ritmo) y la superficie
//    se arrastra despacio. "Jiggle Speed" (_BillowSpeed) = velocidad del temblor.
//  - Más abollada a escala pequeña (segunda octava del ruido): bultitos de espuma.
//  - Celdas de burbujitas dibujadas encima (voronoi 3D en el espacio de cada bola): "Bubble Cells" (_Wisp) =
//    cuánto se notan (0 = nada).
//  - Brillos de mojado: puntos blancos duros donde la luz rebota. "Glint Color/Size/Softness" (_RimColor,
//    _RimSize, _RimEdgeSmoothness); alpha del color = intensidad.
//  - Al final de su vida (Break Up Start) se rompe en burbujitas igual que el humo.

#ifndef RACOON_TOON_FOAM_INCLUDED
#define RACOON_TOON_FOAM_INCLUDED

struct ToonFoamParticle
{
    float3 center;
    float size;
    float age;
    float seed;
    float isParticle;
};

ToonFoamParticle ToonFoam_Particle(float4 uv0, float4 uv1)
{
    ToonFoamParticle p;
    p.isParticle = uv1.w > 0.0 ? 1.0 : 0.0;
    p.center = uv1.w > 0.0 ? float3(uv0.zw, uv1.x) : TransformObjectToWorld(float3(0, 0, 0));
    p.size = uv1.w > 0.0 ? uv1.w : 1.0;
    p.age = uv1.w > 0.0 ? uv1.y : 0.0;
    p.seed = uv1.z;
    return p;
}

float ToonFoam_Time()
{
    return _Time.y;
}

// Ruido triplanar: sin costuras y sin necesitar UVs de la malla.
float4 ToonFoam_Noise(UnityTexture2D noiseTex, float3 p, float3 n)
{
    float3 w = pow(abs(n), 4.0);
    w /= max(w.x + w.y + w.z, 1e-4);
    float4 x = SAMPLE_TEXTURE2D_LOD(noiseTex.tex, noiseTex.samplerstate, p.zy, 0);
    float4 y = SAMPLE_TEXTURE2D_LOD(noiseTex.tex, noiseTex.samplerstate, p.xz, 0);
    float4 z = SAMPLE_TEXTURE2D_LOD(noiseTex.tex, noiseTex.samplerstate, p.xy, 0);
    return x * w.x + y * w.y + z * w.z;
}

// Igual que el humo: al final cada burbuja se encoge hasta desaparecer, cada una a su ritmo.
float ToonFoam_BubbleScale(ToonFoamParticle part, float bubbleOrder, float breakUpStart, out float k)
{
    k = saturate((part.age - breakUpStart) / max(1.0 - breakUpStart, 1e-3));
    float order = saturate(bubbleOrder + (frac(part.seed * 7.31 + bubbleOrder * 3.17) - 0.5) * 0.3);
    return 1.0 - smoothstep(0.0, lerp(0.55, 1.0, order), k);
}

// Temblor de gelatina: cada burbuja late a su ritmo; un pelín más al principio de la vida (acaba de salir).
float ToonFoam_Jiggle(ToonFoamParticle part, float bubbleOrder, float speed)
{
    float t = ToonFoam_Time() * speed * 6.0;
    float phase = part.seed * 40.0 + bubbleOrder * 9.0;
    float settle = lerp(1.0, 0.45, saturate(part.age * 12.0));
    return 1.0 + (sin(t + phase) * 0.035 + sin(t * 1.7 + phase * 1.3) * 0.02) * settle;
}

// Punto de una burbuja en la dirección dir: abollado por el ruido (grande, canal R) y con bultitos (pequeño, G).
float3 ToonFoam_BubblePoint(UnityTexture2D noiseTex, float3 dir, float3 bubbleCenter, float bubbleRadius,
    ToonFoamParticle part, float noiseScale, float lumpiness, float3 noiseOffset)
{
    float3 q = (bubbleCenter + dir * bubbleRadius - part.center) / part.size; // Dentro de la bola: -0.5..0.5
    float lump = ToonFoam_Noise(noiseTex, q * noiseScale + noiseOffset, dir).r;
    float fine = ToonFoam_Noise(noiseTex, q * noiseScale * 3.1 + noiseOffset * 1.7, dir).g;
    float bump = lumpiness * ((lump - 0.5) * 2.0 + (fine - 0.5) * 0.8);
    return bubbleCenter + dir * (bubbleRadius * (1.0 + bump));
}

void ToonFoamVertex_float(float3 PositionWS, float3 NormalWS, float4 UV0, float4 UV1, UnityTexture2D NoiseTex,
    float NoiseScale, float Lumpiness, float BillowSpeed, float BreakUpStart, float BreakUpSpread, float Wisp,
    out float3 PositionOS, out float3 NormalOS)
{
    ToonFoamParticle part = ToonFoam_Particle(UV0, UV1);

    float3 dir;
    float3 bubbleCenter;
    float bubbleRadius;
    float bubbleOrder;
    if (part.isParticle > 0.5)
    {
        dir = normalize(NormalWS);
        bubbleRadius = UV0.y * part.size;
        bubbleOrder = UV0.x;
        bubbleCenter = PositionWS - dir * bubbleRadius;
    }
    else
    {
        float3 offset = PositionWS - part.center;
        bubbleRadius = max(length(offset), 1e-4);
        dir = offset / bubbleRadius;
        bubbleOrder = 1.0;
        bubbleCenter = part.center;
    }

    float k;
    bubbleRadius *= ToonFoam_BubbleScale(part, bubbleOrder, BreakUpStart, k) * ToonFoam_Jiggle(part, bubbleOrder, BillowSpeed);
    bubbleCenter += (bubbleCenter - part.center) * (BreakUpSpread * k);

    // La superficie se arrastra despacio (la espuma no está quieta del todo).
    float3 noiseOffset = float3(part.seed * 13.7, part.seed * 7.13 + ToonFoam_Time() * BillowSpeed * 0.05, part.seed * 3.31);
    float3 p0 = ToonFoam_BubblePoint(NoiseTex, dir, bubbleCenter, bubbleRadius, part, NoiseScale, Lumpiness, noiseOffset);

    float3 helper = abs(dir.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
    float3 tangent = normalize(cross(helper, dir));
    float3 bitangent = cross(dir, tangent);
    const float e = 0.08;
    float3 p1 = ToonFoam_BubblePoint(NoiseTex, normalize(dir + tangent * e), bubbleCenter, bubbleRadius, part, NoiseScale, Lumpiness, noiseOffset);
    float3 p2 = ToonFoam_BubblePoint(NoiseTex, normalize(dir + bitangent * e), bubbleCenter, bubbleRadius, part, NoiseScale, Lumpiness, noiseOffset);
    float3 n = cross(p1 - p0, p2 - p0);
    float3 normalWS = dot(n, n) > 1e-14 ? normalize(n) : dir;
    if (dot(normalWS, dir) < 0.0) normalWS = -normalWS;

    PositionOS = TransformWorldToObject(p0);
    NormalOS = TransformWorldToObjectNormal(normalWS);
}

// ---------------- Celdas de burbujitas (voronoi 3D) ----------------

float3 ToonFoam_Hash3(float3 p)
{
    p = frac(p * float3(443.897, 441.423, 437.195));
    p += dot(p, p.yxz + 19.19);
    return frac((p.xxy + p.yxx) * p.zyx);
}

// Distancia al borde entre celdas (F2 - F1): pequeña en las paredes de las burbujitas.
float ToonFoam_CellEdge(float3 p)
{
    float3 cell = floor(p);
    float3 f = frac(p);
    float f1 = 8.0, f2 = 8.0;
    [unroll] for (int z = -1; z <= 1; z++)
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
    {
        float3 o = float3(x, y, z);
        float3 r = o + ToonFoam_Hash3(cell + o) - f;
        float d = dot(r, r);
        if (d < f1) { f2 = f1; f1 = d; }
        else if (d < f2) { f2 = d; }
    }
    return sqrt(f2) - sqrt(f1);
}

void ToonFoamFragment_float(float3 PositionWS, float3 NormalWS, float4 UV0, float4 UV1,
    float4 BaseColor, float4 ColorShaded, float SelfShadingSize, float ShadowEdgeSize,
    float4 ColorShadedExtra, float SelfShadingSizeExtra, float VolumeShading, float BottomShade,
    float CameraLight, float3 CameraLightDirection, float LightContribution,
    float4 RimColor, float RimSize, float RimEdgeSmoothness, float BreakUpStart, float Wisp,
    out float3 Color, out float Alpha)
{
    ToonFoamParticle part = ToonFoam_Particle(UV0, UV1);
    float3 N = normalize(NormalWS);
    float3 V = GetWorldSpaceNormalizeViewDir(PositionWS);
    float3 rel = (PositionWS - part.center) / part.size;

    float k;
    float bubbleRadius = UV0.y * part.size * ToonFoam_BubbleScale(part, UV0.x, BreakUpStart, k) * part.isParticle;
    float3 bubbleRel = part.isParticle * (PositionWS - N * bubbleRadius - part.center) / part.size;

    float3 mainDir = normalize(float3(0.4, 0.8, -0.3));
    float3 lightColor = float3(1, 1, 1);
#if !defined(SHADERGRAPH_PREVIEW)
    Light mainLight = GetMainLight();
    mainDir = mainLight.direction;
    lightColor = mainLight.color;
#endif
    float3 cameraDir = SafeNormalize(mul(CameraLightDirection, (float3x3)UNITY_MATRIX_V));
    float3 L = SafeNormalize(lerp(mainDir, cameraDir, CameraLight));
    float3 tint = lerp(float3(1, 1, 1), lightColor, LightContribution);

    // Tonos planos como el humo: claro, sombra y núcleo de la sombra (tintes del color base).
    float lambert = dot(N, L) * 0.5 + 0.5;
    float shade = lambert + VolumeShading * 2.0 * dot(bubbleRel, L);
    shade -= BottomShade * saturate(-rel.y * 2.0);
    float aa = fwidth(lambert) + ShadowEdgeSize;
    float lit = smoothstep(SelfShadingSize - aa, SelfShadingSize + aa, shade);
    float core = smoothstep(SelfShadingSizeExtra - aa, SelfShadingSizeExtra + aa, shade);
    float3 color = BaseColor.rgb * lerp(ColorShaded.rgb, float3(1, 1, 1), lit);
    color = lerp(BaseColor.rgb * ColorShadedExtra.rgb, color, core);

    // Burbujitas: paredes finas de las celdas, más oscuras en la sombra y más claras en la luz (como espuma de
    // verdad, que brilla en los bordes de cada burbuja). Se apagan con la distancia para que no hagan ruido.
    float3 cellPos = rel * 7.0 + part.seed * 17.0;
    float edge = ToonFoam_CellEdge(cellPos);
    float width = fwidth(edge) * 1.5 + 0.02;
    float wall = 1.0 - smoothstep(0.04, 0.04 + width, edge);
    float far = saturate(1.0 - fwidth(cellPos.x) * 1.2);
    wall *= Wisp * far;
    color = lerp(color, color * lerp(0.78, 1.08, lit), wall);

    // Brillos de mojado: puntos duros donde el reflejo de la luz apunta a la cámara (solo en el lado iluminado).
    float3 H = SafeNormalize(L + V);
    float spec = dot(N, H);
    float glintSoft = max(RimEdgeSmoothness * 0.5, 1e-4);
    float glint = smoothstep(RimSize - glintSoft, RimSize + glintSoft, spec) * lit;
    // Unos cuantos más pequeños por las celdas (cada burbujita su brillo).
    glint = max(glint, smoothstep(RimSize - 0.05 - glintSoft, RimSize - 0.05 + glintSoft, spec) * wall * lit);
    color = lerp(color, RimColor.rgb, glint * RimColor.a);

    color *= lerp(0.97, 1.03, part.seed);

    Color = color * tint;
    Alpha = 1.0;
}

void ToonFoamVertex_half(half3 PositionWS, half3 NormalWS, half4 UV0, half4 UV1, UnityTexture2D NoiseTex,
    half NoiseScale, half Lumpiness, half BillowSpeed, half BreakUpStart, half BreakUpSpread, half Wisp,
    out half3 PositionOS, out half3 NormalOS)
{
    float3 p, n;
    ToonFoamVertex_float(PositionWS, NormalWS, UV0, UV1, NoiseTex, NoiseScale, Lumpiness, BillowSpeed,
        BreakUpStart, BreakUpSpread, Wisp, p, n);
    PositionOS = p;
    NormalOS = n;
}

void ToonFoamFragment_half(half3 PositionWS, half3 NormalWS, half4 UV0, half4 UV1,
    half4 BaseColor, half4 ColorShaded, half SelfShadingSize, half ShadowEdgeSize,
    half4 ColorShadedExtra, half SelfShadingSizeExtra, half VolumeShading, half BottomShade,
    half CameraLight, half3 CameraLightDirection, half LightContribution,
    half4 RimColor, half RimSize, half RimEdgeSmoothness, half BreakUpStart, half Wisp,
    out half3 Color, out half Alpha)
{
    float3 c;
    float a;
    ToonFoamFragment_float(PositionWS, NormalWS, UV0, UV1, BaseColor, ColorShaded, SelfShadingSize,
        ShadowEdgeSize, ColorShadedExtra, SelfShadingSizeExtra, VolumeShading, BottomShade, CameraLight,
        CameraLightDirection, LightContribution, RimColor, RimSize, RimEdgeSmoothness, BreakUpStart, Wisp, c, a);
    Color = c;
    Alpha = a;
}

#endif
