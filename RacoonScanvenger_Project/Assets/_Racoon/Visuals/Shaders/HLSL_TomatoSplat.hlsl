// Mancha de tomate en pantalla (SG_UI_TomatoSplat). El RUIDO viene de los nodos de Unity del Shader Graph
// (Gradient Noise x2 para el contorno orgánico, Voronoi para las gotas); aquí solo se le da forma y color:
//  - Mancha principal: círculo deformado por el ruido, borde nítido (cartoon, como pintura).
//  - Sombreado hacia el contorno: centro claro -> rojo más oscuro -> línea de borde aún más oscura.
//  - Brillo de pintura húmeda arriba a la izquierda.
//  - Gotas sueltas alrededor (celdas Voronoi), del color del borde.
// Color del vértice (RawImage.color): A = transparencia; R y G desplazan el ruido (cada mancha distinta, en el grafo).

#ifndef RACOON_TOMATO_SPLAT_INCLUDED
#define RACOON_TOMATO_SPLAT_INCLUDED

void TomatoSplat_float(float2 UV, float4 VColor, float Noise, float Detail, float Drops,
                       float4 Core, float4 Edge, float4 Rim, float Wobble, float DropSize,
                       out float3 Color, out float Alpha)
{
    float2 p = UV - 0.5;
    float r = length(p) * 2.0;                       // 0 centro, 1 borde del quad

    // Radio de la mancha deformado por los dos ruidos (lóbulos grandes + mordiscos pequeños).
    float radius = 0.62 + (Noise - 0.5) * Wobble + (Detail - 0.5) * Wobble * 0.45;
    radius = min(radius, 0.82);                       // nunca toca el borde del quad
    float body = r / max(radius, 0.05);               // <1 dentro de la mancha

    float aaBody = max(fwidth(body), 1e-4);
    float inside = 1.0 - smoothstep(1.0 - aaBody, 1.0 + aaBody, body);

    // Gotas: celdas Voronoi en un anillo alrededor de la mancha.
    float ring = smoothstep(0.55, 0.72, r) * (1.0 - smoothstep(0.86, 0.97, r));
    float aaDrop = max(fwidth(Drops), 1e-4);
    float drop = (1.0 - smoothstep(DropSize - aaDrop, DropSize + aaDrop, Drops)) * ring;

    // Sombreado por bandas hacia el contorno (toon): claro -> borde -> línea.
    float shade = saturate(body);
    float band = smoothstep(0.58, 0.64, shade + (Detail - 0.5) * 0.12);
    float3 color = lerp(Core.rgb, Edge.rgb, band);
    float line_ = smoothstep(0.88, 0.92, shade);
    color = lerp(color, Rim.rgb, line_);

    // Brillo húmedo (óvalo arriba a la izquierda, mordido por el ruido).
    float2 h = (p - float2(-0.13, 0.14)) * float2(1.0, 1.5);
    float hl = 1.0 - smoothstep(0.085, 0.1, length(h) + (Detail - 0.5) * 0.06);
    color = lerp(color, lerp(Core.rgb, float3(1.0, 1.0, 1.0), 0.55), hl * 0.85);

    // Fuera de la mancha, las gotas van del color del borde.
    color = lerp(Edge.rgb, color, inside);

    Color = color;
    Alpha = saturate(max(inside, drop)) * VColor.a;
}

#endif
