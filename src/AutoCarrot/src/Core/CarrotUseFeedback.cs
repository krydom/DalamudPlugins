namespace AutoCarrot.Core;

internal readonly record struct ItemActionObservation(ushort Sequence, bool Queued, bool Casting, float AnimationLock)
{
    public bool Idle => !Queued && !Casting && float.IsFinite(AnimationLock) && AnimationLock <= 0;
}

internal readonly record struct CarrotUseFeedback(bool RetrySoon, string? Detail)
{
    // An unknown/UI return is not a rejection. A quick retry is allowed only
    // when the direct action call rejected execution and left no new action,
    // queue, cast or animation lock behind. Receipt/count checks still win.
    public static CarrotUseFeedback FromAction(bool accepted, ItemActionObservation before, ItemActionObservation after) =>
        new(!accepted && before.Idle && after.Idle && before.Sequence == after.Sequence,
            $"动作接口={accepted}，序号={before.Sequence}→{after.Sequence}，排队={after.Queued}，读条={after.Casting}，动作锁={after.AnimationLock:F3}");
}
