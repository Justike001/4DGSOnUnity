// SPDX-License-Identifier: MIT
//
// SplatFX — point d'extension ADDITIF pour les effets par gaussienne.
//
// Ce fichier n'introduit AUCUN comportement par defaut : si aucun abonne n'est
// enregistre, le pointeur statique est null et le cout se limite a une
// comparaison par objet de splats et par image. Aucun shader du paquet n'est
// modifie, aucun asset d'origine n'est touche.
//
// Point d'appel : Gaussian4DSplatRenderSystem.RenderSplatObject, juste apres
// CalcViewData (qui vient d'ecrire _SplatViewData et _SplatPosDisplaced pour
// l'instant courant) et juste avant DrawProcedural. L'abonne recoit donc, pour
// chaque objet de splats, les buffers deja remplis et peut moduler l'alpha par
// gaussienne (ex. Radial Reveal) dans le meme CommandBuffer, sans changer
// l'ordre de rendu ni le rendu d'origine.
//
// Desabonnement : retirer le handler de afterViewData4D. Le rendu redevient
// alors strictement identique a celui d'avant l'ajout de ce fichier.

using UnityEngine;
using UnityEngine.Rendering;

namespace GaussianSplatting4D.Runtime
{
    public static class SplatFXHook
    {
        /// <summary>
        /// Appele juste apres CalcViewData et juste avant le dessin, pour chaque
        /// objet de splats 4D. Les buffers sont remplis pour l'instant courant.
        /// </summary>
        /// <param name="cmd">CommandBuffer de la passe en cours (ordre garanti).</param>
        /// <param name="renderer">L'objet de splats 4D en cours de dessin.</param>
        /// <param name="viewData">Buffer _SplatViewData (SplatViewData, 40 octets), deja rempli.</param>
        /// <param name="posDisplaced">Buffer _SplatPosDisplaced (float3, espace objet, instant courant).</param>
        /// <param name="splatCount">Nombre de gaussiennes de l'objet.</param>
        public delegate void AfterViewDataHandler(
            CommandBuffer cmd,
            Gaussian4DSplatRenderer renderer,
            GraphicsBuffer viewData,
            GraphicsBuffer posDisplaced,
            int splatCount);

        /// <summary>
        /// Null par defaut : aucun cout quand aucun effet n'est actif.
        /// </summary>
        public static AfterViewDataHandler afterViewData4D;
    }
}
