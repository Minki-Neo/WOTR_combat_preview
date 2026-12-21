using System;

namespace CombatPreview
{
    [Flags]
    internal enum PreviewFrameWork { None = 0, Weapon = 1, Spell = 2, WeaponAndSpell = Weapon | Spell }

    internal sealed class PreviewFrameTiming
    {
        internal struct Totals
        {
            internal long Frames, Over33Ms, Over100Ms;
            internal double Seconds;
            internal float MaximumSeconds;

            internal void Add(float delta)
            {
                Frames++;
                Seconds += delta;
                MaximumSeconds = Math.Max(MaximumSeconds, delta);
                if (delta > .033333f) Over33Ms++;
                if (delta > .1f) Over100Ms++;
            }
        }

        readonly Totals[] groups = new Totals[4];
        int? currentFrame;
        PreviewFrameWork work;

        internal Totals For(PreviewFrameWork kind) => groups[(int)kind];

        internal void Advance(int frame, float previousFrameSeconds)
        {
            if (currentFrame == frame) return;
            if (currentFrame == unchecked(frame - 1) && previousFrameSeconds > 0 && !float.IsInfinity(previousFrameSeconds))
                groups[(int)work].Add(previousFrameSeconds);
            currentFrame = frame;
            work = PreviewFrameWork.None;
        }

        internal void Mark(PreviewFrameWork kind) => work |= kind;

        internal void Clear(bool keepCurrentFrame)
        {
            Array.Clear(groups, 0, groups.Length);
            if (keepCurrentFrame) return;
            currentFrame = null;
            work = PreviewFrameWork.None;
        }
    }
}
