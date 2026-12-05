#!/usr/bin/env python3
"""Smoke test S4 (coordenador) — dotnet run + HTTP, Development/InMemory, :5276.
Cobre: zonas, fora da área, cancelamento+estorno (pix pago e não pago),
KDS (fila/aceitar/recusar/avançar/comanda), retirada com código, parceiro
de entrega ao ficar pronto, admin (menu/preço/promoção/papéis) e pausa 1 clique.
Uso: python3 smoke_s4.py  (BFF já rodando em http://localhost:5276)
"""
import hashlib
import hmac
import json
import sys
import urllib.request
from datetime import datetime, timedelta, timezone

BASE = "http://localhost:5276"
SECRET = "dev-only-webhook-secret-change-me"
PASS = FAIL = 0
FAILURES = []


def check(name, cond, extra=""):
    global PASS, FAIL
    if cond:
        PASS += 1
        print(f"  PASS {name}")
    else:
        FAIL += 1
        FAILURES.append(name)
        print(f"  FAIL {name} {extra}")


def req(method, path, body=None, token=None, headers=None):
    data = json.dumps(body).encode() if body is not None else None
    r = urllib.request.Request(BASE + path, data=data, method=method)
    r.add_header("Content-Type", "application/json")
    if token:
        r.add_header("Authorization", f"Bearer {token}")
    for k, v in (headers or {}).items():
        r.add_header(k, v)
    try:
        with urllib.request.urlopen(r) as resp:
            return resp.status, json.loads(resp.read() or b"{}")
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            return e.code, json.loads(raw or b"{}")
        except json.JSONDecodeError:
            return e.code, {"raw": raw.decode(errors="replace")}


def sign(payment_id, ts, request_id="smoke-s4-req-1"):
    manifest = f"id:{payment_id};request-id:{request_id};ts:{ts};"
    return hmac.new(SECRET.encode(), manifest.encode(), hashlib.sha256).hexdigest()


def add_pizza(token, flavor="margherita"):
    s, b = req("POST", "/api/cart/items",
               {"storeId": "centro", "kind": "pizza", "flavorIds": [flavor],
                "size": "M", "quantity": 1}, token)
    assert s == 201, f"add pizza falhou: {s} {b}"


def create_order(token, fulfillment="pickup", payment="cash_on_delivery", **kw):
    body = {"fulfillment": fulfillment, "paymentMethod": payment}
    body.update(kw)
    return req("POST", "/api/checkout/orders", body, token)


def register(name, email):
    s, b = req("POST", "/api/account/register",
               {"name": name, "email": email, "password": "Senha@123"})
    assert s == 201, f"register falhou: {s} {b}"
    return b.get("accessToken")


def me_id(token):
    s, b = req("GET", "/api/account/me", token=token)
    assert s == 200, f"/me falhou: {s} {b}"
    return b.get("id") or b.get("userId") or b.get("user_id")


print("== setup: cliente + admin demo + store_admin ==")
client = register("Cliente S4", "cliente-s4@exemplo.com")
check("cliente registrado", bool(client))
s, b = req("POST", "/auth/login",
           {"email": "admin@pizzaria.local", "password": "Admin@123"})
check("login demo 200", s == 200, f"({s} {b})")
demo = b.get("accessToken")
check("demo token presente", bool(demo))
s, b = req("GET", "/api/account/me", token=demo)
check("demo /me 404 (demo nao eh AppUser; comportamento pre-existente S1)",
      s == 404 and b.get("error") == "user_not_found", f"({s} {b})")
admin2 = register("Admin Loja S4", "admin-loja-s4@exemplo.com")
uid = me_id(admin2)
s, b = req("POST", f"/api/admin/users/{uid}/role",
           {"role": "store_admin", "storeId": "centro"}, demo)
check("promover store_admin 200", s == 200, f"({s} {b})")
s, b = req("GET", "/api/account/me", token=admin2)
check("store_admin role+loja", b.get("role") == "store_admin" and b.get("storeId") == "centro", f"({b})")

print("== US-601 zonas ==")
s, zones = req("GET", "/api/stores/centro/delivery-zones")
check("zonas 200 com 2 zonas", s == 200 and len(zones) == 2, f"({s} {zones})")
fees = sorted([z.get("fee") for z in zones])
check("zonas seed 5 e 8", fees == [5, 8] or fees == [5.0, 8.0], f"({fees})")
s, z = req("GET", "/api/admin/stores/centro/delivery-zones", token=demo)
check("admin lista zonas 200", s == 200 and len(z) == 2, f"({s})")
s, b = req("POST", "/api/admin/stores/centro/delivery-zones",
           {"minKm": 5, "maxKm": 3, "fee": 9}, demo)
check("zona invalida 400", s == 400, f"({s} {b})")
s, b = req("POST", "/api/admin/stores/centro/delivery-zones",
           {"minKm": 6, "maxKm": 9, "fee": 12}, admin2)
check("store_admin cria zona 6-9km 201", s in (200, 201), f"({s} {b})")
zone_id = b.get("id")
if zone_id:
    s, b = req("DELETE", f"/api/admin/stores/centro/delivery-zones/{zone_id}", token=demo)
    check("zona teste removida", s in (200, 204), f"({s})")

print("== endereco perto e longe ==")
s, a = req("POST", "/api/account/addresses",
           {"label": "Casa", "street": "Rua das Flores, 100", "number": "100",
            "city": "São Paulo", "state": "SP", "zipCode": "01000-000",
            "latitude": -23.5505, "longitude": -46.6333}, client)
addr_id = a["id"]
s, a2 = req("POST", "/api/account/addresses",
            {"label": "Longe", "street": "Rua Distante, 1", "city": "São Paulo",
             "state": "SP", "zipCode": "01000-000",
             "latitude": -23.6500, "longitude": -46.7500}, client)
addr_far = a2["id"]
add_pizza(client)
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_far, "paymentMethod": "pix"}, client)
codes = [x["code"] for x in p.get("blocked", [])]
check("fora da area bloqueia", "out_of_delivery_area" in codes, f"({codes})")
req("DELETE", "/api/cart", token=client)

print("== US-505 pix nao pago -> cliente cancela, sem estorno ==")
add_pizza(client)
s, o = create_order(client, "pickup", "pix")
check("pix create 201", s == 201, f"({s} {o})")
check("pix awaiting_payment", o.get("status") == "awaiting_payment")
pix1_id, pix1_pay = o["orderId"], o["payment"]["paymentId"]
s, b = req("POST", f"/api/orders/{pix1_id}/cancel", {}, client)
check("cancel pix nao pago 200", s == 200, f"({s} {b})")
check("status cancelled sem refund", b.get("order", {}).get("status") == "cancelled"
      and not b.get("refund"), f"({b})")

print("== US-505 pix pago -> cliente cancela, estorno aprovado ==")
add_pizza(client)
s, o = create_order(client, "pickup", "pix")
pix2_id, pix2_pay = o["orderId"], o["payment"]["paymentId"]
ts = "1764960000"
sig = f"ts={ts},v1={sign(pix2_pay, ts)}"
s, w = req("POST", "/api/payments/mercadopago/webhook",
           {"action": "payment.updated", "type": "payment", "data": {"id": pix2_pay}},
           headers={"x-signature": sig, "x-request-id": "smoke-s4-req-1"})
check("webhook confirma pix2", s == 200 and w.get("status") == "confirmed", f"({s} {w})")
s, b = req("POST", f"/api/orders/{pix2_id}/cancel", {}, client)
check("cancel pix pago 200", s == 200, f"({s} {b})")
check("status refunded", b.get("order", {}).get("status") == "refunded", f"({b})")
check("refund approved valor total", b.get("refund", {}).get("status") == "approved"
      and b["refund"].get("amount") == 49.90, f"({b.get('refund')})")

print("== US-505 cliente nao cancela preparing (403); admin cancela sem motivo 400 ==")
add_pizza(client)
s, o = create_order(client, "pickup", "cash_on_delivery")
cash1 = o["orderId"]
check("dinheiro confirmed", o.get("status") == "confirmed")
s, b = req("POST", f"/api/stores/centro/kds/orders/{cash1}/accept", {}, admin2)
check("KDS accept 200 preparing", s == 200 and b.get("status") == "preparing", f"({s} {b})")
s, b = req("POST", f"/api/orders/{cash1}/cancel", {}, client)
check("cliente cancela preparing 403", s == 403, f"({s} {b})")
s, b = req("POST", f"/api/orders/{cash1}/cancel", {}, admin2)
check("admin cancela preparing sem motivo 200 (regra: motivo so p/ ready+)",
      s == 200 and b.get("order", {}).get("status") == "cancelled", f"({s} {b})")
add_pizza(client)
s, o = create_order(client, "pickup", "cash_on_delivery")
cash1b = o["orderId"]
req("POST", f"/api/stores/centro/kds/orders/{cash1b}/accept", {}, admin2)
s, b = req("POST", f"/api/orders/{cash1b}/cancel", {"reason": "cliente pediu"}, admin2)
check("admin cancela preparing c/ motivo 200", s == 200, f"({s} {b})")

print("== US-1001 KDS reject ==")
add_pizza(client)
s, o = create_order(client, "pickup", "cash_on_delivery")
rej = o["orderId"]
s, b = req("POST", f"/api/stores/centro/kds/orders/{rej}/reject", {}, admin2)
check("reject sem motivo 400", s == 400, f"({s} {b})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{rej}/reject",
           {"reason": "sem ingrediente"}, admin2)
check("reject c/ motivo 200 cancelled", s == 200 and b.get("status") == "cancelled", f"({s} {b})")

print("== US-603 retirada: KDS, codigo, ticket, confirmacao ==")
add_pizza(client)
s, o = create_order(client, "pickup", "cash_on_delivery")
pk = o["orderId"]
s, q = req("GET", "/api/stores/centro/kds/queue", token=admin2)
ids = [x.get("orderId") for x in q]
check("fila KDS tem pedido", pk in ids, f"({ids})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/accept", {}, admin2)
check("accept retirada 200", s == 200, f"({s} {b})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/advance", {}, admin2)
check("advance -> ready", s == 200 and b.get("order", {}).get("status") == "ready", f"({s} {b})")
s, det = req("GET", f"/api/orders/{pk}", token=client)
code = det.get("pickupCode")
check("codigo 4 digitos no detalhe", isinstance(code, str) and len(code) == 4 and code.isdigit(), f"({code})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/confirm-pickup",
           {"code": "0000"}, admin2)
check("codigo errado 400", s == 400, f"({s} {b})")
s, t = req("GET", f"/api/stores/centro/kds/orders/{pk}/ticket", token=admin2)
check("ticket 200 com itens", s == 200 and len(t.get("items", [])) == 1, f"({s} {t})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/confirm-pickup",
           {"code": code}, admin2)
check("codigo certo -> picked_up", s == 200 and b.get("status") == "picked_up", f"({s} {b})")

print("== US-602 entrega: dispatch ao ficar ready, out_for_delivery ==")
add_pizza(client)
s, o = create_order(client, "delivery", "cash_on_delivery", addressId=addr_id)
dl = o["orderId"]
s, b = req("GET", f"/api/orders/{dl}/delivery", token=client)
check("delivery 404 antes do ready", s == 404, f"({s})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{dl}/accept", {}, admin2)
check("accept entrega 200", s == 200, f"({s} {b})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{dl}/advance", {}, admin2)
check("advance entrega -> ready", s == 200 and b.get("order", {}).get("status") == "ready", f"({s} {b})")
s, d = req("GET", f"/api/orders/{dl}/delivery", token=client)
check("dispatch existe c/ rastreio FAKE-", s == 200
      and str(d.get("trackingCode", "")).startswith("FAKE-"), f"({s} {d})")
s, b = req("POST", f"/api/orders/{dl}/cancel", {}, client)
check("cliente cancela out? (ready) 403", s == 403, f"({s} {b})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{dl}/advance", {}, admin2)
check("advance -> out_for_delivery", s == 200 and b.get("order", {}).get("status") == "out_for_delivery", f"({s} {b})")
s, b = req("POST", f"/api/orders/{dl}/cancel", {"reason": "endereco errado"}, admin2)
check("admin cancela out_for_delivery 200", s == 200, f"({s} {b})")

print("== US-1002 admin: menu, promocao, papeis ==")
s, b = req("POST", "/api/admin/stores/centro/menu",
           {"id": "teste-s4", "name": "Pizza Teste S4", "description": "teste",
            "price": 39.90, "category": "salgada",
            "ingredients": ["mussarela"], "available": True}, admin2)
check("admin cria item 200/201", s in (200, 201), f"({s} {b})")
s, m = req("GET", "/api/stores/centro/menu?q=teste")
names = [x.get("name") for x in m]
check("item novo no menu publico", "Pizza Teste S4" in names, f"({names})")
s, b = req("POST", "/api/admin/stores/centro/menu",
           {"id": "x", "name": "X", "price": 1}, client)
check("cliente cria item 403", s == 403, f"({s} {b})")
s, b = req("POST", "/api/admin/stores/jardins/menu",
           {"id": "x", "name": "X", "price": 1}, admin2)
check("store_admin centro em jardins 403", s == 403, f"({s} {b})")
now = datetime.now(timezone.utc)
s, b = req("POST", "/api/admin/stores/centro/promotions",
           {"name": "Promo S4", "description": "teste", "discountType": "percent",
            "discountValue": 10, "validFrom": now.isoformat(),
            "validTo": (now + timedelta(days=7)).isoformat(), "active": True}, admin2)
check("admin cria promocao 200/201", s in (200, 201), f"({s} {b})")
promo_id = b.get("id")
s, pl = req("GET", "/api/stores/centro/promotions")
check("promocao publica listada", s == 200 and any(p.get("name") == "Promo S4" for p in pl), f"({s} {pl})")
s, b = req("DELETE", f"/api/admin/stores/centro/menu/teste-s4", token=admin2)
check("item teste removido", s in (200, 204), f"({s})")
if promo_id:
    s, b = req("DELETE", f"/api/admin/stores/centro/promotions/{promo_id}", token=admin2)
    check("promocao teste removida", s in (200, 204), f"({s})")

print("== US-1003 pausa 1 clique reflete no menu ==")
s, b = req("POST", "/api/stores/centro/menu/calabresa/toggle-availability", {}, admin2)
check("toggle pausa 200", s == 200, f"({s} {b})")
s, m = req("GET", "/api/stores/centro/menu?category=salgada")
names = [x.get("id") or x.get("name") for x in m]
check("calabresa fora do menu", "calabresa" not in names, f"({names})")
s, b = req("POST", "/api/stores/centro/menu/calabresa/toggle-availability", {}, admin2)
check("toggle reativa 200", s == 200, f"({s} {b})")
s, m = req("GET", "/api/stores/centro/menu?category=salgada")
names = [x.get("id") or x.get("name") for x in m]
check("calabresa de volta", "calabresa" in names, f"({names})")
s, b = req("POST", "/api/stores/centro/menu/calabresa/toggle-availability", {}, client)
check("cliente toggle 403", s == 403, f"({s} {b})")

print("== pedido finalizado nao cancela ==")
s, b = req("POST", f"/api/orders/{pk}/cancel", {}, client)
check("picked_up nao cancela 400", s == 400, f"({s} {b})")

print(f"\nSMOKE S4 (coordenador): {PASS} PASS, {FAIL} FAIL")
if FAILURES:
    print("Falhas:", FAILURES)
sys.exit(1 if FAIL else 0)
