// AgentClient.cs — Built-in pipeline, area frame + reset colors
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable] public class AgentPos { public int x; public int y; }
[Serializable] public class AreaDTO { public int x; public int y; public int w; public int h; }
[Serializable] public class Snapshot {
    public string type;
    public int step;
    public int width;
    public int height;
    public AreaDTO area;
    public bool reset;
    public AgentPos agent;
}

public class AgentClient : MonoBehaviour
{
    [Header("Socket")]
    public string host = "127.0.0.1";
    public int port = 50007;

    [Header("Grid & Visual")]
    public GameObject agentPrefab;     // Sphere prefab
    public float cellSize = 1.2f;
    public float lerpSpeed = 8f;

    [Tooltip("Construye la grilla al iniciar para no ver pantalla vacía.")]
    public bool prebuildGrid = true;
    public int expectedWidth = 14;     // Debe coincidir con grid_w del server
    public int expectedHeight = 10;    // Debe coincidir con grid_h del server

    public Color baseColor    = new Color(0.95f, 0.95f, 0.95f);
    public Color visitedColor = new Color(0.20f, 0.60f, 1.00f);
    public Color agentColor   = new Color(0.95f, 0.30f, 0.30f);

    [Header("Area frame")]
    public Color areaLineColor = new Color(0.1f, 0.9f, 0.3f);
    public float areaLineWidth = 0.05f;

    GameObject agentGO;
    Dictionary<(int,int), Renderer> tileMap = new Dictionary<(int,int), Renderer>();
    int gridW, gridH; bool gridBuilt = false;

    // Área visual
    GameObject areaGO; LineRenderer areaLR;
    AreaDTO lastArea;

    // net
    volatile bool running;
    TcpClient client;
    Thread netThread;
    StringBuilder sb = new StringBuilder();
    Queue<Action> mainQ = new Queue<Action>();

    // movement
    Vector3 _target; bool _hasTarget = false;

    void Awake()
    {
    #if UNITY_EDITOR
        // Forzar Built-in (por si alguna calidad tenía SRP)
        GraphicsSettings.defaultRenderPipeline = null;  // nuevo
        QualitySettings.renderPipeline = null;          // mantiene el de calidad
        Debug.Log("[AgentClient] Forzado Built-in Render Pipeline (Editor).");
    #endif
    }

    void Start()
    {
        if (agentPrefab == null) { Debug.LogError("Asigna agentPrefab (Sphere)."); enabled = false; return; }

        if (prebuildGrid) EnsureGrid(expectedWidth, expectedHeight);

        running = true;
        netThread = new Thread(NetLoop) { IsBackground = true };
        netThread.Start();
    }

    void Update()
    {
        lock (mainQ) { while (mainQ.Count > 0) mainQ.Dequeue()?.Invoke(); }
        if (agentGO && _hasTarget)
            agentGO.transform.position = Vector3.Lerp(agentGO.transform.position, _target, Time.deltaTime * lerpSpeed);
    }

    void OnApplicationQuit()
    {
        running = false;
        try { client?.Close(); } catch {}
        try { netThread?.Join(200); } catch {}
    }

    // ================== RED ==================
    void NetLoop()
    {
        while (running)
        {
            try {
                using (client = new TcpClient()) {
                    client.NoDelay = true;
                    client.Connect(host, port);
                    var stream = client.GetStream();
                    byte[] buf = new byte[4096];

                    while (running && client.Connected) {
                        if (!stream.DataAvailable) { Thread.Sleep(5); continue; }
                        int n = stream.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        sb.Append(Encoding.UTF8.GetString(buf, 0, n));

                        int nl;
                        while ((nl = sb.ToString().IndexOf('\n')) >= 0) {
                            string line = sb.ToString(0, nl).Trim();
                            sb.Remove(0, nl + 1);
                            if (line.Length == 0) continue;

                            var snap = JsonUtility.FromJson<Snapshot>(line);
                            if (snap != null && snap.type == "agent_state")
                                EnqueueMain(() => ApplySnapshot(snap));
                        }
                    }
                }
            } catch { Thread.Sleep(600); }
        }
    }
    void EnqueueMain(Action a) { lock (mainQ) mainQ.Enqueue(a); }

    // ================== VISUAL ==================
    Shader cachedShader;
    Shader GetShader()
    {
        if (cachedShader != null) return cachedShader;
        // Fallbacks seguros en Built-in
        var s = Shader.Find("Standard");
        if (s == null) s = Shader.Find("Unlit/Color");
        if (s == null) s = Shader.Find("Legacy Shaders/Diffuse");
        cachedShader = s;
        return cachedShader;
    }

    void SetColor(Material m, Color c)
    {
        if (m == null) return;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color"))     m.SetColor("_Color", c);
        m.color = c;
    }

    void EnsureGrid(int w, int h)
    {
        if (gridBuilt) return;
        gridW = w; gridH = h;

        var sh = GetShader();

        // Tiles
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.transform.localScale = new Vector3(cellSize, cellSize, 1f);
            quad.transform.rotation = Quaternion.Euler(90, 0, 0);
            quad.transform.position = GridToWorld(x, y) + new Vector3(0, -0.51f, 0);
            quad.name = $"Tile_{x}_{y}";

            var r = quad.GetComponent<Renderer>();
            r.material = sh ? new Material(sh) : new Material(r.sharedMaterial);
            SetColor(r.material, baseColor);

            tileMap[(x, y)] = r;
        }

        // Agente
        agentGO = Instantiate(agentPrefab);
        agentGO.name = "Agent";
        agentGO.transform.position = GridToWorld(0, 0);
        var ar = agentGO.GetComponentInChildren<Renderer>();
        if (ar)
        {
            if (sh) ar.material = new Material(sh);
            SetColor(ar.material, agentColor);
        }

        // LineRenderer para el marco del área
        areaGO = new GameObject("AreaFrame");
        areaLR = areaGO.AddComponent<LineRenderer>();
        areaLR.loop = true;
        areaLR.useWorldSpace = true;
        areaLR.positionCount = 5; // p0..p3 + p0
        areaLR.widthMultiplier = areaLineWidth;
        var lrMat = new Material(Shader.Find("Unlit/Color"));
        lrMat.color = areaLineColor;
        areaLR.material = lrMat;

        gridBuilt = true;
    }

    void RebuildGridIfChanged(int w, int h)
    {
        if (!gridBuilt || (w == gridW && h == gridH)) return;
        foreach (var kv in tileMap) if (kv.Value) Destroy(kv.Value.gameObject);
        tileMap.Clear();
        if (agentGO) Destroy(agentGO);
        if (areaGO) Destroy(areaGO);
        gridBuilt = false;
        EnsureGrid(w, h);
        lastArea = null;
    }

    Vector3 GridToWorld(int gx, int gy) => new Vector3(gx * cellSize, 0f, gy * cellSize);

    void DrawArea(AreaDTO a)
    {
        if (areaLR == null) return;

        float half = cellSize * 0.5f;
        Vector3 up = new Vector3(0, 0.01f, 0);

        // Esquinas externas del rectángulo (alineadas al borde exterior de celdas)
        var p0 = GridToWorld(a.x,        a.y)        + new Vector3(-half, 0, -half) + up;
        var p1 = GridToWorld(a.x + a.w,  a.y)        + new Vector3( half, 0, -half) + up;
        var p2 = GridToWorld(a.x + a.w,  a.y + a.h)  + new Vector3( half, 0,  half) + up;
        var p3 = GridToWorld(a.x,        a.y + a.h)  + new Vector3(-half, 0,  half) + up;

        areaLR.SetPositions(new[] { p0, p1, p2, p3, p0 });
    }

    void ClearAllTiles()
    {
        foreach (var kv in tileMap)
        {
            var r = kv.Value; if (!r) continue;
            if (!r.material.name.EndsWith("(Instance)"))
                r.material = new Material(r.material);
            SetColor(r.material, baseColor);
        }
    }

    void ApplySnapshot(Snapshot s)
    {
        if (!gridBuilt) EnsureGrid(s.width, s.height);
        else RebuildGridIfChanged(s.width, s.height);

        // Área (dibuja solo si cambia)
        if (s.area != null && (lastArea == null ||
            lastArea.x != s.area.x || lastArea.y != s.area.y ||
            lastArea.w != s.area.w || lastArea.h != s.area.h))
        {
            lastArea = s.area;
            DrawArea(s.area);
        }

        // Reset de colores cuando el servidor lo indique
        if (s.reset) ClearAllTiles();

        // Mover agente
        _target = GridToWorld(s.agent.x, s.agent.y);
        _hasTarget = true;

        // Pintar celda visitada
        if (tileMap.TryGetValue((s.agent.x, s.agent.y), out var rend))
        {
            if (!rend.material.name.EndsWith("(Instance)"))
                rend.material = new Material(rend.material);
            SetColor(rend.material, visitedColor);
        }
    }
}