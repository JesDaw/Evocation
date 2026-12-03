// AIRng.cs -- reproducible, KEYED random draws for the AI (no UnityEngine.Random).
//
// Why keyed and stateless:
//   * A draw is a pure function of (seed, decisionSerial, key, salt).  It does not depend on
//     list order, how many candidates exist, or how many other draws happened first, so the
//     decision noise for "candidate K in decision S" is reproducible from the trace alone.
//   * "Sampled once per substantive decision" is therefore automatic: re-evaluating the same
//     decision serial returns the same factor.
using System;

namespace AIEnemy
{
    public static class AIMath
    {
        public static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * Clamp01(t); }
        public static bool IsFinite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }
        public static float Tanh(float v) { return (float)Math.Tanh(v); }
        public static float Exp(float v) { return (float)Math.Exp(v); }
    }

    public static class AIRng
    {
        // SplitMix64 finalizer
        static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public static ulong Hash(ulong seed, int serial, int key, int salt)
        {
            ulong h = seed + 0x9E3779B97F4A7C15UL;
            h = Mix(h ^ (ulong)(uint)serial * 0xD6E8FEB86659FD93UL);
            h = Mix(h ^ (ulong)(uint)key * 0xA0761D6478BD642FUL);
            h = Mix(h ^ (ulong)(uint)salt * 0xE7037ED1A0B428DBUL);
            return h;
        }

        /// <summary>Uniform double in [0,1).</summary>
        public static double Uniform01(ulong seed, int serial, int key, int salt)
        {
            return (Hash(seed, serial, key, salt) >> 11) * (1.0 / 9007199254740992.0);
        }

        // Salts keep independent uses of the same (serial,key) from correlating.
        public const int SaltDecisionNoise = 1;
        public const int SaltTemplateDraw = 2;
        public const int SaltSpacingNoise = 3;
        public const int SaltSessionSeed = 4;

        /// <summary>Decision noise factor Uniform(1-n, 1) for one candidate (n clamped to [0,1]).</summary>
        public static float DecisionNoiseFactor(ulong seed, int decisionSerial, int candidateKey, float noise)
        {
            float n = AIMath.Clamp01(noise);
            if (n <= 0f) return 1f;
            double u = Uniform01(seed, decisionSerial, candidateKey, SaltDecisionNoise);
            return (float)(1.0 - n * u);
        }

        /// <summary>Signed value in (-1,1) for execution-spacing noise (sampled once per commitment).</summary>
        public static float SignedUnit(ulong seed, int commitmentId, int key)
        {
            double u = Uniform01(seed, commitmentId, key, SaltSpacingNoise);
            return (float)(2.0 * u - 1.0);
        }

        public static int Index(ulong seed, int serial, int key, int count)
        {
            if (count <= 0) return -1;
            int i = (int)(Uniform01(seed, serial, key, SaltTemplateDraw) * count);
            return i >= count ? count - 1 : i;
        }

        /// <summary>Derive a per-session seed from any 32-bit base (e.g. an inspector seed or time).</summary>
        public static ulong SeedFrom(int baseSeed)
        {
            return Mix((ulong)(uint)baseSeed + 0x1234567UL) ^ Mix(0xC0FFEEUL + (ulong)(uint)baseSeed);
        }
    }
}
