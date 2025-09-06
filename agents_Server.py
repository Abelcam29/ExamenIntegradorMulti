# agents_server.py
import json, socket, threading, time
import agentpy as ap

class AreaWalker(ap.Agent):
    def setup(self):
        m = self.model
        A = m.area
        self.ax0, self.ay0 = A['x'], A['y']
        self.ax1 = A['x'] + A['w'] - 1
        self.ay1 = A['y'] + A['h'] - 1
        self.x, self.y = self.ax0, self.ay0
        self._start = (self.x, self.y)

    def step(self):
        # Avanza raster y detecta si vuelve al inicio
        reset = False
        if self.x < self.ax1:
            self.x += 1
        else:
            self.x = self.ax0
            if self.y < self.ay1:
                self.y += 1
            else:
                self.y = self.ay0
                # Acaba de wrapear; si llegó al inicio, marcar reset
                if (self.x, self.y) == self._start:
                    reset = True
        return reset

class AreaScanModel(ap.Model):
    def setup(self):
        p = self.p
        self.dt = p.get('dt', 0.2)
        self.grid_w = p.get('grid_w', 14)
        self.grid_h = p.get('grid_h', 10)
        self.area = p.get('area', {'x': 2, 'y': 2, 'w': 8, 'h': 5})
        ax, ay, aw, ah = self.area['x'], self.area['y'], self.area['w'], self.area['h']
        assert 0 <= ax < self.grid_w and 0 <= ay < self.grid_h
        assert ax + aw <= self.grid_w and ay + ah <= self.grid_h
        self.agent = AreaWalker(self)

    def step(self):
        return self.agent.step()  # devuelve True si hay reset

class JSONServer:
    def __init__(self, host='127.0.0.1', port=50007):
        self.host, self.port = host, port
        self.clients, self.running = [], True
        self.lock = threading.Lock()
    def start(self): threading.Thread(target=self._run, daemon=True).start()
    def _run(self):
        import socket as sk
        with sk.socket(sk.AF_INET, sk.SOCK_STREAM) as s:
            s.setsockopt(sk.SOL_SOCKET, sk.SO_REUSEADDR, 1)
            s.bind((self.host, self.port)); s.listen(5)
            print(f"[SERVER] Escuchando en {self.host}:{self.port}")
            while self.running:
                conn, addr = s.accept()
                print(f"[SERVER] Cliente: {addr}")
                with self.lock: self.clients.append(conn)
                threading.Thread(target=self._handle, args=(conn,), daemon=True).start()
    def _handle(self, conn):
        try:
            while self.running: time.sleep(0.1)
        finally:
            with self.lock:
                if conn in self.clients: self.clients.remove(conn)
            try: conn.close()
            except: pass
    def broadcast(self, obj):
        data = (json.dumps(obj) + "\n").encode('utf-8')
        dead = []
        with self.lock:
            for c in self.clients:
                try: c.sendall(data)
                except: dead.append(c)
            for c in dead:
                try: self.clients.remove(c)
                except: pass
    def stop(self): self.running = False

def main():
    params = {
        'dt': 0.2,
        'grid_w': 14,
        'grid_h': 10,
        'area': {'x': 2, 'y': 2, 'w': 8, 'h': 5},
        'steps': 999999
    }
    model = AreaScanModel(params); model.setup()
    server = JSONServer(); server.start()
    print("[MAIN] Simulación iniciada. Abre Unity como cliente.")
    try:
        step = 0
        while step < params['steps']:
            reset = model.step(); step += 1
            payload = {
                "type": "agent_state",
                "step": step,
                "width": model.grid_w,
                "height": model.grid_h,
                "area": model.area,          # <--- enviamos el rectángulo
                "reset": bool(reset),        # <--- true cuando regresa al inicio
                "agent": {"x": model.agent.x, "y": model.agent.y}
            }
            server.broadcast(payload)
            time.sleep(model.dt)
    except KeyboardInterrupt:
        pass
    finally:
        server.stop(); print("[MAIN] Simulación detenida.")

if __name__ == "__main__":
    main()
