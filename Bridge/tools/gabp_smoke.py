#!/usr/bin/env python3
"""A minimal GABP client: LSP-framed gabp/1 JSON over TCP. Usage: gabp_smoke.py PORT TOKEN [tool [json-args]]"""
import json, socket, sys, uuid

def send(sock, msg):
    body = json.dumps(msg).encode()
    sock.sendall(b"Content-Length: %d\r\n\r\n" % len(body) + body)

def recv(sock, buf):
    while True:
        head_end = buf.find(b"\r\n\r\n")
        if head_end >= 0:
            headers = buf[:head_end].decode()
            length = int([h.split(":")[1] for h in headers.split("\r\n") if h.lower().startswith("content-length")][0])
            start = head_end + 4
            if len(buf) >= start + length:
                body = buf[start:start + length]
                del buf[:start + length]
                return json.loads(body)
        chunk = sock.recv(65536)
        if not chunk:
            raise EOFError("connection closed")
        buf += chunk

def request(sock, buf, method, params):
    rid = str(uuid.uuid4())
    send(sock, {"v": "gabp/1", "id": rid, "type": "request", "method": method, "params": params})
    while True:
        msg = recv(sock, buf)
        if msg.get("type") == "response" and msg.get("id") == rid:
            return msg
        # events (system/log and the like) are skipped

port, token = int(sys.argv[1]), sys.argv[2]
tool = sys.argv[3] if len(sys.argv) > 3 else None
args = json.loads(sys.argv[4]) if len(sys.argv) > 4 else {}
sock = socket.create_connection(("127.0.0.1", port), timeout=30)
buf = bytearray()
hello = request(sock, buf, "session/hello", {"token": token, "bridgeVersion": "1.1.2", "platform": "linux", "launchId": str(uuid.uuid4()), "clientInfo": {"name": "rwai-smoke", "version": "0"}})
res = hello.get("result", {})
print("hello:", json.dumps({k: res.get(k) for k in ("agentId", "app", "schemaVersion")}))
tools = request(sock, buf, "tools/list", {})
names = [t["name"] for t in tools.get("result", {}).get("tools", [])]
print(f"tools: {len(names)}")
print("rwai tools:", [n for n in names if n.startswith("rwai/")])
print("rimbridge tools:", [n for n in names if n.startswith("rimbridge/")][:12])
if tool:
    reply = request(sock, buf, "tools/call", {"name": tool, "arguments": args})
    print(json.dumps(reply, indent=1)[:4000])
