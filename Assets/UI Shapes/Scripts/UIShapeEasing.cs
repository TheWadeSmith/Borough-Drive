using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Curve shapes for a state cross-fade: maps the fade's linear progress onto an
    /// <see cref="EasingMethod"/>.
    /// </summary>
    internal static class UIShapeEasing
    {
        /// <summary>Lowest Easing Strength. Every method is at its gentlest here.</summary>
        internal const int MinStrength = 1;

        /// <summary>Highest Easing Strength.</summary>
        internal const int MaxStrength = 10;

        /// <summary>The Easing Strength at which every method draws its classic curve.</summary>
        internal const int DefaultStrength = 3;

        // Back's classic overshoot constant, reached at DefaultStrength.
        const float BackConstant = 1.70158f;

        // Widens the overshoot of the In Out form of Back, as the classic curve does.
        const float BackInOutWiden = 1.525f;

        /// <summary>
        /// Remaps <paramref name="t"/>, a cross-fade's linear progress. Returns exactly 0 at 0 and
        /// exactly 1 at 1 for every method and strength, so a transition always lands on its target.
        /// Back, Elastic and Bounce leave the 0 to 1 range in between.
        /// </summary>
        /// <remarks>
        /// Strength means a different thing per family, chosen so <see cref="DefaultStrength"/> is
        /// the classic curve in all of them: the power for Ease In, Out and In Out; a multiplier on
        /// the overshoot constant for Back; the number of half-wobbles for Elastic; the number of
        /// bounce segments for Bounce.
        /// </remarks>
        internal static float Evaluate(EasingMethod method, int strength, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            int s = Mathf.Clamp(strength, MinStrength, MaxStrength);

            switch (method)
            {
                case EasingMethod.EaseIn:
                    return Power(t, s);
                case EasingMethod.EaseOut:
                    return 1f - Power(1f - t, s);
                case EasingMethod.EaseInOut:
                    return t < 0.5f ? Power(2f * t, s) * 0.5f
                                    : 1f - Power(2f - 2f * t, s) * 0.5f;

                // Out is In mirrored through the centre, which is what keeps both ends exact.
                case EasingMethod.EaseInBack:
                    return InBack(t, BackConstant * s / DefaultStrength);
                case EasingMethod.EaseOutBack:
                    return 1f - InBack(1f - t, BackConstant * s / DefaultStrength);
                case EasingMethod.EaseInOutBack:
                {
                    float c = BackConstant * s / DefaultStrength * BackInOutWiden;
                    return t < 0.5f ? InBack(2f * t, c) * 0.5f
                                    : 1f - InBack(2f - 2f * t, c) * 0.5f;
                }

                case EasingMethod.EaseOutElastic:
                    return OutElastic(t, s);
                case EasingMethod.EaseInElastic:
                    return 1f - OutElastic(1f - t, s);
                case EasingMethod.EaseInOutElastic:
                    return t < 0.5f ? 0.5f - OutElastic(1f - 2f * t, s) * 0.5f
                                    : 0.5f + OutElastic(2f * t - 1f, s) * 0.5f;

                case EasingMethod.EaseOutBounce:
                    return OutBounce(t, s + 1);
                case EasingMethod.EaseInBounce:
                    return 1f - OutBounce(1f - t, s + 1);
                case EasingMethod.EaseInOutBounce:
                    return t < 0.5f ? 0.5f - OutBounce(1f - 2f * t, s + 1) * 0.5f
                                    : 0.5f + OutBounce(2f * t - 1f, s + 1) * 0.5f;

                default:
                    return t;
            }
        }

        // Integer power, so strength 2 is exactly quadratic and strength 3 exactly cubic. A loop
        // beats Mathf.Pow here: the exponent is a small whole number and this runs every frame of
        // every fade.
        static float Power(float t, int n)
        {
            float r = t;
            for (int i = 1; i < n; i++) r *= t;
            return r;
        }

        // Pulls back below 0 before running to 1. Exact at both ends for any overshoot constant.
        static float InBack(float t, float c) => t * t * ((c + 1f) * t - c);

        // Rings around the target with a fixed decay, so the wobble always settles by the end of the
        // fade however many half-wobbles the strength asks for. An odd count keeps the last one an
        // overshoot rather than an undershoot.
        static float OutElastic(float t, int strength)
        {
            return 1f - Mathf.Pow(2f, -10f * t) * Mathf.Cos(t * (2 * strength + 1) * Mathf.PI);
        }

        // The classic bounce generalised to any number of segments. Raw segment widths are
        // 1, 1, 1/2, 1/4 ... and segment i peaks at 1 - 4^-i, which reproduces the classic constants
        // exactly at 4 segments. Every segment is the same parabola, so the curve ends on 1 whatever
        // the count.
        static float OutBounce(float t, int segments)
        {
            float total = 1f;
            float width = 1f;
            for (int i = 1; i < segments; i++)
            {
                total += width;
                width *= 0.5f;
            }

            float steepness = total * total;
            float raw = t * total; // position in raw width units
            if (raw < 1f) return steepness * t * t;

            float start = 1f;
            float peakDrop = 0.25f; // 4^-i, i = 1
            width = 1f;
            for (int i = 1; i < segments; i++)
            {
                // the last segment also takes anything float error pushed past its end
                if (raw < start + width || i == segments - 1)
                {
                    float d = t - (start + width * 0.5f) / total;
                    return steepness * d * d + (1f - peakDrop);
                }
                start += width;
                width *= 0.5f;
                peakDrop *= 0.25f;
            }
            return 1f;
        }
    }
}
