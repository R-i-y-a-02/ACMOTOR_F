using UnityEngine;
using Unity.Barracuda;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

// ================================================================
//  CWRUFaultDetector  -  AI + Blockchain
//  Motor colour is handled by MotorColorController (separate script)
//  Compatible: Unity 2019.4-6, Barracuda 1.x, C# 7.3
// ================================================================
public class CWRUFaultDetector : MonoBehaviour
{
    [Header("AI Model")]
    public NNModel modelAsset;

    [Header("Motor Setup")]
    public GameObject motorObject;
    public bool changeAllChildParts = true;

    [Header("Detection Strategy")]
    public DetectionMode detectionMode = DetectionMode.Hybrid;

    [Header("Hybrid Settings")]
    [Range(0f,1f)] public float aiWeight = 0.3f;

    [Header("Settings")]
    public float confidenceThreshold = 0.25f;
    public bool  enableManualTesting = true;

    [Header("Blockchain Logging")]
    [Range(0f,1f)] public float blockchainLogThreshold = 0.55f;
    public float blockchainCooldown = 2.0f;

    [Header("Motor Fault Colours (for MotorColorController)")]
    public Color normalColor    = Color.green;
    public Color innerRaceColor = Color.yellow;
    public Color ballColor      = Color.magenta;
    public Color outerRaceColor = Color.red;

    public enum DetectionMode { Hybrid, RuleBased, AiOnly }
    public enum FaultType     { Normal=0, InnerRace=1, Ball=2, OuterRace=3 }

    // Public state read by CWRUUIDisplay
    public FaultType currentFault      { get; private set; }
    public float     currentConfidence { get; private set; }
    public float[]   classProbabilities{ get; private set; }
    public float     currentRMS        { get; private set; }
    public float     simulationTime    { get; set; }
    public int       currentPhase      { get; set; }

    private IWorker worker;
    private bool    aiModelLoaded = false;
    private float[] aiProbabilities;
    private float[] ruleProbabilities;

    // Colour controller — found automatically at Start
    private MotorColorController _colorCtrl;

    private const int   SEGMENT_LENGTH = 2048;
    private const int   NPERSEG        = 512;
    private const int   NOVERLAP       = 384;
    private const float ROTATION_FREQ  = 29.95f;
    private const float BPFO           = 107.91f;
    private const float BPFI           = 162.19f;
    private const float BSF            = 71.86f;
    private const int   SAMPLING_RATE  = 12000;

    // ── Blockchain ────────────────────────────────────────────
    public class FaultEvent
    {
        public string faultType;
        public float  confidence;
        public float  simulationTime;
        public string realTimestamp;
        public int    phase;
        public float  rmsValue;
        public string severity;
    }

    public class Block
    {
        public int        index;
        public string     timestamp;
        public FaultEvent data;
        public string     previousHash;
        public string     hash;
        public int        nonce;

        public string ComputeHash()
        {
            string raw = index + "|" + timestamp + "|" + data.faultType + "|" +
                         data.confidence.ToString("F4") + "|" +
                         data.simulationTime.ToString("F3") + "|" +
                         data.realTimestamp + "|" + data.phase + "|" +
                         data.rmsValue.ToString("F4") + "|" +
                         data.severity + "|" + previousHash + "|" + nonce;
            SHA256 sha = SHA256.Create();
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            sha.Dispose();
            StringBuilder sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    private readonly List<Block>  _chain          = new List<Block>();
    private FaultType             _lastLoggedFault = FaultType.Normal;
    private float                 _lastLogTime     = -999f;
    private readonly Queue<Block> _pendingBlocks   = new Queue<Block>();
    private readonly object       _pendingLock     = new object();

    public IReadOnlyList<Block> Chain      => _chain;
    public int                  BlockCount => _chain.Count;

    public bool IsChainValid
    {
        get
        {
            for (int i = 1; i < _chain.Count; i++)
            {
                if (_chain[i].hash != _chain[i].ComputeHash())  return false;
                if (_chain[i].previousHash != _chain[i-1].hash) return false;
            }
            return true;
        }
    }

    public List<Block> GetRecentBlocks(int count = 60)
    {
        int start = Mathf.Max(0, _chain.Count - count);
        return _chain.GetRange(start, _chain.Count - start);
    }

    void CreateGenesisBlock()
    {
        Block g        = new Block();
        g.index        = 0;
        g.timestamp    = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        g.data         = new FaultEvent { faultType = "GENESIS", severity = "NONE" };
        g.previousHash = "0000000000000000";
        g.nonce        = 0;
        g.hash         = g.ComputeHash();
        _chain.Add(g);
    }

    void LogFaultToChain(FaultType fault, float confidence, float rms)
    {
        if (confidence < blockchainLogThreshold) return;
        bool cooldownOk   = (simulationTime - _lastLogTime) >= blockchainCooldown;
        bool faultChanged = (fault != _lastLoggedFault);
        if (!faultChanged && !cooldownOk) return;

        string sev;
        if (fault == FaultType.Normal) { sev = "NONE"; }
        else
        {
            float score = confidence * rms;
            if      (score > 6.0f) sev = "CRITICAL";
            else if (score > 3.5f) sev = "HIGH";
            else if (score > 1.5f) sev = "MEDIUM";
            else                   sev = "LOW";
        }

        FaultEvent fe     = new FaultEvent();
        fe.faultType      = fault.ToString();
        fe.confidence     = confidence;
        fe.simulationTime = simulationTime;
        fe.realTimestamp  = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        fe.phase          = currentPhase;
        fe.rmsValue       = rms;
        fe.severity       = sev;

        Block block        = new Block();
        block.index        = _chain.Count;
        block.timestamp    = fe.realTimestamp;
        block.data         = fe;
        block.previousHash = _chain[_chain.Count - 1].hash;
        block.nonce        = 0;

        Block cap = block;
        ThreadPool.QueueUserWorkItem(delegate
        {
            while (!cap.ComputeHash().StartsWith("00")) cap.nonce++;
            cap.hash = cap.ComputeHash();
            lock (_pendingLock) _pendingBlocks.Enqueue(cap);
        });

        _lastLoggedFault = fault;
        _lastLogTime     = simulationTime;
    }

    // ── Start ─────────────────────────────────────────────────
    void Start()
    {
        classProbabilities = new float[4];
        aiProbabilities    = new float[4];
        ruleProbabilities  = new float[4];
        currentFault       = FaultType.Normal;
        currentConfidence  = 1.0f;

        CreateGenesisBlock();

        if (modelAsset != null && detectionMode != DetectionMode.RuleBased)
        {
            try
            {
                Model model = ModelLoader.Load(modelAsset);
                worker = WorkerFactory.CreateWorker(WorkerFactory.Type.CSharpBurst, model);
                aiModelLoaded = true;
                Debug.Log("[Detector] AI loaded.");
            }
            catch (System.Exception e) { Debug.LogWarning("[Detector] AI failed: " + e.Message); }
        }

        // Find MotorColorController — on motor or any child
        if (motorObject != null)
            _colorCtrl = motorObject.GetComponentInChildren<MotorColorController>();

        if (_colorCtrl == null)
            _colorCtrl = FindObjectOfType<MotorColorController>();

        if (_colorCtrl != null)
            Debug.Log("[Detector] MotorColorController found.");
        else
            Debug.LogWarning("[Detector] MotorColorController NOT found. Add it to acmotorfinal.");
    }

    // ── Update ────────────────────────────────────────────────
    void Update()
    {
        lock (_pendingLock)
        {
            while (_pendingBlocks.Count > 0)
            {
                Block b = _pendingBlocks.Dequeue();
                _chain.Add(b);
                string h = b.hash.Length >= 12 ? b.hash.Substring(0, 12) + "..." : b.hash;
                Debug.Log("[Chain] #" + b.index + " " + b.data.faultType +
                          " " + (b.data.confidence * 100f).ToString("F0") +
                          "% Sev=" + b.data.severity + " " + h);
            }
        }

        if (!enableManualTesting) return;
        if (Input.GetKeyDown(KeyCode.Alpha1)) ForceSet(FaultType.Normal);
        if (Input.GetKeyDown(KeyCode.Alpha2)) ForceSet(FaultType.InnerRace);
        if (Input.GetKeyDown(KeyCode.Alpha3)) ForceSet(FaultType.Ball);
        if (Input.GetKeyDown(KeyCode.Alpha4)) ForceSet(FaultType.OuterRace);
    }

    void ForceSet(FaultType ft)
    {
        currentFault = ft;
        ApplyFaultColor(ft);
        LogFaultToChain(ft, 1.0f, 0f);
    }

    void ApplyFaultColor(FaultType ft)
    {
        if (_colorCtrl != null)
            _colorCtrl.SetFault((int)ft);
    }

    // ── Signal analysis ───────────────────────────────────────
    public void AnalyzeSignal(float[] signal)
    {
        if (signal == null || signal.Length != SEGMENT_LENGTH) return;
        try
        {
            currentRMS = Mathf.Sqrt(signal.Select(x => x * x).Average());

            if (detectionMode == DetectionMode.RuleBased || detectionMode == DetectionMode.Hybrid)
            {
                DetectFaultRuleBased(signal);
                if (detectionMode == DetectionMode.RuleBased)
                {
                    ApplyFaultColor(currentFault);
                    LogFaultToChain(currentFault, currentConfidence, currentRMS);
                    return;
                }
            }

            if ((detectionMode == DetectionMode.AiOnly ||
                 detectionMode == DetectionMode.Hybrid) && aiModelLoaded)
                PredictFaultAI(ExtractFeatures(signal));

            if (detectionMode == DetectionMode.Hybrid)
                CombinePredictions();

            ApplyFaultColor(currentFault);
            LogFaultToChain(currentFault, currentConfidence, currentRMS);
        }
        catch (System.Exception e) { Debug.LogError("[Detector] " + e.Message); }
    }

    void CombinePredictions()
    {
        float ruleE = Entropy(ruleProbabilities);
        float aiE   = Entropy(aiProbabilities);
        float w     = aiWeight;
        if (aiE   > 1.2f) w *= 0.5f;
        if (ruleE < 0.5f) w *= 0.7f;
        w = Mathf.Clamp01(w);

        for (int i = 0; i < 4; i++)
            classProbabilities[i] = aiProbabilities[i]*w + ruleProbabilities[i]*(1f-w);
        float sum = classProbabilities.Sum();
        if (sum > 0) for (int i = 0; i < 4; i++) classProbabilities[i] /= sum;

        int bi = 0; float bp = classProbabilities[0];
        for (int i = 1; i < 4; i++)
            if (classProbabilities[i] > bp) { bp = classProbabilities[i]; bi = i; }
        currentFault      = (FaultType)bi;
        currentConfidence = bp;
    }

    float Entropy(float[] p)
    {
        float e = 0f;
        foreach (float v in p) if (v > 0.001f) e -= v * Mathf.Log(v, 2);
        return e;
    }

    void DetectFaultRuleBased(float[] signal)
    {
        float[] spectrum = ComputeFFT(signal);
        float innerP = GetBandPower(spectrum, BPFI, 10f);
        float ballP  = GetBandPower(spectrum, BSF,   8f);
        float outerP = GetBandPower(spectrum, BPFO, 10f);
        float rms    = Mathf.Sqrt(signal.Select(x => x * x).Average());
        float peak   = signal.Max() - signal.Min();

        for (int i = 0; i < 4; i++) ruleProbabilities[i] = 0.02f;

        if (rms < 2.5f && peak < 5.0f)
        {
            ruleProbabilities[0] = 0.88f;
            ruleProbabilities[1] = ruleProbabilities[2] = ruleProbabilities[3] = 0.04f;
        }
        else
        {
            float total = innerP + ballP + outerP;
            if (total > 0.1f)
            {
                float maxP  = Mathf.Max(innerP, Mathf.Max(ballP, outerP));
                float boost = 0.75f / maxP * total;
                ruleProbabilities[0] = 0.05f;
                ruleProbabilities[1] = Mathf.Clamp(innerP/total*boost + Random.Range(-0.03f,0.03f),0f,0.92f);
                ruleProbabilities[2] = Mathf.Clamp(ballP /total*boost + Random.Range(-0.03f,0.03f),0f,0.92f);
                ruleProbabilities[3] = Mathf.Clamp(outerP/total*boost + Random.Range(-0.03f,0.03f),0f,0.92f);
            }
            else
            {
                if      (rms > 6.0f) ruleProbabilities[3] = 0.80f;
                else if (rms > 4.5f) ruleProbabilities[1] = 0.78f;
                else                  ruleProbabilities[2] = 0.76f;
            }
        }

        float s = ruleProbabilities.Sum();
        for (int i = 0; i < 4; i++) ruleProbabilities[i] /= s;

        if (detectionMode == DetectionMode.RuleBased)
        {
            System.Array.Copy(ruleProbabilities, classProbabilities, 4);
            int bi = 0; float bp = classProbabilities[0];
            for (int i = 1; i < 4; i++)
                if (classProbabilities[i] > bp) { bp = classProbabilities[i]; bi = i; }
            currentFault      = (FaultType)bi;
            currentConfidence = bp;
        }
    }

    float[] ComputeFFT(float[] signal)
    {
        int n = Mathf.Min(signal.Length, 2048);
        float[] spec = new float[n/2];
        for (int k = 0; k < n/2; k++)
        {
            float re = 0f, im = 0f;
            for (int i = 0; i < n; i++)
            {
                float a = -2f*Mathf.PI*k*i/n;
                re += signal[i]*Mathf.Cos(a); im += signal[i]*Mathf.Sin(a);
            }
            spec[k] = Mathf.Sqrt(re*re+im*im)/n;
        }
        return spec;
    }

    float GetBandPower(float[] spec, float cf, float bw)
    {
        float fpb = (float)SAMPLING_RATE/spec.Length/2f;
        int   cb  = Mathf.RoundToInt(cf/fpb);
        int   bwb = Mathf.RoundToInt(bw/fpb);
        float p   = 0f;
        for (int i = Mathf.Max(0,cb-bwb); i < Mathf.Min(spec.Length,cb+bwb); i++)
            p += spec[i]*spec[i];
        return p;
    }

    void PredictFaultAI(float[,] features)
    {
        int ts = features.GetLength(0), fs = features.GetLength(1);
        float[] flat = new float[ts*fs];
        int idx = 0;
        for (int i = 0; i < ts; i++) for (int j = 0; j < fs; j++) flat[idx++] = features[i,j];

        Tensor input  = new Tensor(new TensorShape(1,ts,fs), flat);
        worker.Execute(input);
        Tensor output = worker.PeekOutput();

        float[] raw = new float[4];
        for (int i = 0; i < 4; i++) raw[i] = output[i]/0.5f;
        float maxV = raw.Max(), sumE = 0f;
        for (int i = 0; i < 4; i++) { aiProbabilities[i] = Mathf.Exp(raw[i]-maxV); sumE += aiProbabilities[i]; }
        for (int i = 0; i < 4; i++) aiProbabilities[i] /= sumE;

        if (detectionMode == DetectionMode.AiOnly)
        {
            System.Array.Copy(aiProbabilities, classProbabilities, 4);
            int bi = 0; float bp = classProbabilities[0];
            for (int i = 1; i < 4; i++)
                if (classProbabilities[i] > bp) { bp = classProbabilities[i]; bi = i; }
            currentFault = (FaultType)bi; currentConfidence = bp;
        }
        input.Dispose();
    }

    float[,] ExtractFeatures(float[] signal)
    {
        float mean = signal.Average();
        float std  = Mathf.Sqrt(signal.Select(x => (x-mean)*(x-mean)).Average());
        float[] norm = signal.Select(x => (x-mean)/(std+1e-8f)).ToArray();

        int hop = NPERSEG-NOVERLAP, nf = (SEGMENT_LENGTH-NPERSEG)/hop+1, fb = NPERSEG/2+1;
        float[,] stft = ComputeSTFT(norm,nf,fb);
        float[]  env  = ComputeEnvelope(norm,nf);
        float[]  spec = ComputeSpectrum(env);

        float[,] feat = new float[nf, fb*3];
        for (int t = 0; t < nf; t++)
            for (int f = 0; f < fb; f++)
            {
                feat[t,f]       = stft[t,f];
                feat[t,fb+f]    = env[Mathf.Min(t,env.Length-1)];
                feat[t,2*fb+f]  = spec[Mathf.Min(t,spec.Length-1)];
            }

        float fsum = 0f;
        for (int i = 0; i < nf; i++) for (int j = 0; j < fb*3; j++) fsum += feat[i,j];
        float fm = fsum/(nf*fb*3), fv = 0f;
        for (int i = 0; i < nf; i++) for (int j = 0; j < fb*3; j++) fv += (feat[i,j]-fm)*(feat[i,j]-fm);
        float fs2 = Mathf.Sqrt(fv/(nf*fb*3));
        for (int i = 0; i < nf; i++) for (int j = 0; j < fb*3; j++)
            feat[i,j] = (feat[i,j]-fm)/(fs2+1e-10f);
        return feat;
    }

    float[,] ComputeSTFT(float[] sig, int nf, int fb)
    {
        int hop = NPERSEG-NOVERLAP;
        float[,] s = new float[nf,fb];
        for (int frame = 0; frame < nf; frame++)
        {
            int st = frame*hop;
            for (int k = 0; k < fb; k++)
            {
                float re=0f,im=0f;
                for (int n=0; n < NPERSEG && st+n < sig.Length; n++)
                {
                    float w2 = 0.5f*(1f-Mathf.Cos(2f*Mathf.PI*n/(NPERSEG-1)));
                    float a  = -2f*Mathf.PI*k*n/NPERSEG;
                    re += sig[st+n]*w2*Mathf.Cos(a); im += sig[st+n]*w2*Mathf.Sin(a);
                }
                s[frame,k] = Mathf.Log(1f+Mathf.Sqrt(re*re+im*im));
            }
        }
        return s;
    }

    float[] ComputeEnvelope(float[] sig, int ol)
    {
        int ds=32; float[] e=new float[ol];
        for (int i=0; i<ol; i++)
        {
            float sum2=0f; int cnt=0;
            for (int j=0; j<ds && i*ds+j<sig.Length; j++) { sum2+=Mathf.Abs(sig[i*ds+j]); cnt++; }
            e[i] = cnt>0 ? sum2/cnt : 0f;
        }
        return e;
    }

    float[] ComputeSpectrum(float[] env)
    {
        int n=env.Length, h=n/2; float[] s=new float[h];
        for (int k=0; k<h; k++)
        {
            float re=0f,im=0f;
            for (int i=0; i<n; i++) { float a=-2f*Mathf.PI*k*i/n; re+=env[i]*Mathf.Cos(a); im+=env[i]*Mathf.Sin(a); }
            s[k]=Mathf.Sqrt(re*re+im*im);
        }
        return s;
    }

    public float[] GetPredictions() => classProbabilities;

    void OnDestroy() { if (worker!=null) worker.Dispose(); }
}