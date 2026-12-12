// The estimate warns before a training run. It never blocks a start (TR-3.1).
public class TrainFitResult {
    public readonly string State;
    public readonly long NeedMiB;

    public TrainFitResult(string state, long needMiB) {
        State = state;
        NeedMiB = needMiB;
    }
}

public static class TrainFit {
    // A measured run will replace these four estimates.
    const double BytesPerParam4 = 0.75, BytesPerParam16 = 2.0;
    const long BaseMiB = 1500;
    const double MiBPerToken = 1.5;

    const long DesktopMiB = 1024;    // as in Get-ModelFit
    const long BytesPerMiB = 1048576;
    const double TrainsHereFraction = 0.9;

    public static TrainFitResult Check(long parameters, int bits, int tokens, long gpuTotalMiB, bool nvidia) {
        if (!nvidia) return new TrainFitResult("no NVIDIA GPU", 0);
        if (parameters <= 0 || gpuTotalMiB <= 0) return new TrainFitResult("not known", 0);
        double perParam = bits == 4 ? BytesPerParam4 : BytesPerParam16;
        long weights = (long)(parameters * perParam / BytesPerMiB);
        long need = weights + BaseMiB + (long)(tokens * MiBPerToken);
        long have = gpuTotalMiB - DesktopMiB;
        string state = need <= have * TrainsHereFraction ? "trains here"
                     : need <= have ? "tight" : "too large to train";
        return new TrainFitResult(state, need);
    }
}
