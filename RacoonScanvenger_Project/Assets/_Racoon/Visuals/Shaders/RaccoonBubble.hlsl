// RACOON: «pompa de visión» (la usan FlatKit Stylized Surface, SH_Racoon_LitPompa y SH_Racoon_StylizedLucesURP).
// Los datos los pone cada frame Racoon.VFX.OcclusionBubbles (C#). Dos cosas, las dos con tramado (sin transparencias):
//  - Muebles grandes (bit RACCOON_BUBBLE_LAYER): cuando algo tapa a un jugador, se abre un CÍRCULO en pantalla a su
//    alrededor, con el borde ancho y semitransparente (tramado ordenado). Solo recorta lo que está más cerca de la
//    cámara que él y delante de él en el suelo (ni detrás ni pegado a su lado). La pompa se abre y se cierra suave.
//  - Objetos pequeños (productos): no se recortan a trozos; se desvanecen ENTEROS. El nivel lo decide el C# y viaja en
//    5 bits del rendering layer del renderer (RACCOON_FADE_SHIFT), así no rompe el SRP Batcher.
// No toca el suelo (solo por encima de los pies) ni las sombras.
#ifndef RACCOON_BUBBLE_INCLUDED
#define RACCOON_BUBBLE_INCLUDED

#define RACCOON_MAX_BUBBLES 4
// Bit de rendering layer con el que Racoon.VFX.OcclusionBubbles marca los muebles que se recortan en círculo.
// Lo que no lo lleva no se recorta nunca (los jugadores, por ejemplo).
#define RACCOON_BUBBLE_LAYER (1u << 30)
// Bits 25-29: nivel de desvanecido (0-31) de los objetos pequeños.
#define RACCOON_FADE_SHIFT 25u
#define RACCOON_FADE_MASK 31u

float4 _RaccoonBubbles[RACCOON_MAX_BUBBLES];   // xyz = centro del jugador (pecho), w = altura de sus pies
float4 _RaccoonBubbleOpen[RACCOON_MAX_BUBBLES]; // x = apertura (0 cerrada - 1 abierta), y = semilla del ruido
float4 _RaccoonBubbleParams;                  // x = nº de pompas, y = radio (m), z = borde suave (m), w = margen delante (m)
float4 _RaccoonBubbleShape;                   // x = radio de la columna del cuerpo (m), y = margen a los lados (m)

// Tramado ordenado (Bayer 4x4): una semitransparencia uniforme, sin ruido.
float RaccoonDither(float2 pixel)
{
    uint2 p = uint2(pixel) & 3u;
    static const float m[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    return (m[p.y * 4 + p.x] + 0.5) / 16.0;
}

void RaccoonBubbleClip(float3 positionWS, float4 positionCS)
{
    uint layer = GetMeshRenderingLayer();
    float dither = RaccoonDither(positionCS.xy);

    // Objetos pequeños: enteros, con su nivel de desvanecido.
    uint fadeLevel = (layer >> RACCOON_FADE_SHIFT) & RACCOON_FADE_MASK;
    if (fadeLevel > 0u)
    {
        clip(dither - fadeLevel / 31.0);
        return;
    }

    int count = (int)_RaccoonBubbleParams.x;
    if (count <= 0 || (layer & RACCOON_BUBBLE_LAYER) == 0) return;

    float3 cam = GetCameraPositionWS();
    float3 camForward = -UNITY_MATRIX_V[2].xyz;
    float3 toFrag = positionWS - cam;
    float fragDist = length(toFrag);
    float3 dir = toFrag / max(fragDist, 1e-4);
    float fragDepth = dot(toFrag, camForward);
    float edge = max(_RaccoonBubbleParams.z, 1e-4);

    float cut = 0.0;
    [unroll]
    for (int i = 0; i < RACCOON_MAX_BUBBLES; i++)
    {
        if (i >= count) break;
        float open = _RaccoonBubbleOpen[i].x;
        if (open <= 0.001 || positionWS.y < _RaccoonBubbles[i].w + 0.08) continue;   // cerrada / el suelo

        float3 p = _RaccoonBubbles[i].xyz;
        float3 toPlayer = p - cam;
        // Delante de él según la cámara (profundidad de vista)...
        if (fragDepth >= dot(toPlayer, camForward) - _RaccoonBubbleParams.w) continue;
        // Círculo en pantalla: distancia del jugador al rayo de este píxel (a la distancia del jugador).
        float along = dot(toPlayer, dir);
        float away = length(dir * along - toPlayer);
        float radius = _RaccoonBubbleParams.y * open;

        // ...y delante de él en el suelo (lo que tiene detrás o AL LADO no le tapa, aunque con la cámara inclinada
        // quede «más cerca»). En la columna de su cuerpo basta con no estar detrás; hacia el borde de la pompa hay que
        // estar cada vez más adelantado (sideMargin), así un módulo pegado a su lado no se transparenta. Con transición
        // suave, para que no salga una raya entre módulos.
        float side = 1.0;
        float2 flat = toPlayer.xz;
        float flatLen = length(flat);
        if (flatLen > 0.5)
        {
            float ahead = dot(p.xz - positionWS.xz, flat / flatLen);
            float body = _RaccoonBubbleShape.x;
            float need = _RaccoonBubbleShape.y * saturate((away - body) / max(radius - body, 1e-3));
            side = saturate((ahead - need + 0.05) / 0.2);
            if (side <= 0.0) continue;
        }

        // Dentro: transparente del todo. Borde: franja ancha con tramado que se va cerrando (curva suave).
        float t = saturate((radius + edge * 0.5 - away) / edge);
        float c = t * t * (3.0 - 2.0 * t) * side;
        if (c >= 1.0)
        {
            cut = 1.0;
            break;
        }
        cut = max(cut, c);
    }

    if (cut >= 1.0)
        discard;
    if (cut > 0.0)
        clip(dither - cut);
}

// Para los pases que no tienen la posición en el mundo (profundidad, contorno): se reconstruye del píxel.
void RaccoonBubbleClipCS(float4 positionCS)
{
    uint layer = GetMeshRenderingLayer();
    if ((layer & (RACCOON_BUBBLE_LAYER | (RACCOON_FADE_MASK << RACCOON_FADE_SHIFT))) == 0) return;
    float2 uv = GetNormalizedScreenSpaceUV(positionCS);
    float3 positionWS = ComputeWorldSpacePosition(uv, positionCS.z, UNITY_MATRIX_I_VP);
    RaccoonBubbleClip(positionWS, positionCS);
}

#endif
