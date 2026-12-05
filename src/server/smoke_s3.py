#!/usr/bin/env python3
"""Smoke test S3 (backend) — dotnet run + HTTP, Development/InMemory, :5276.
Cobre: preview (pickup/delivery/bloqueios), create pix/card/dinheiro,
webhook (assinatura, confirmação, idempotência), listagem/detalhe.
Uso: python3 smoke_s3.py  (BFF já rodando em http://localhost:5276)
"""
import hashlib
import hmac
import json
import sys
import urllib.request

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


def sign(payment_id, ts, request_id="smoke-req-1"):
    manifest = f"id:{payment_id};request-id:{request_id};ts:{ts};"
    return hmac.new(SECRET.encode(), manifest.encode(), hashlib.sha256).hexdigest()


print("== S3 smoke: registro/login ==")
email = "smoke-s3@exemplo.com"
s, b = req("POST", "/api/account/register",
           {"name": "Smoke S3", "email": email, "password": "Senha@123"})
check("register 201", s == 201, f"({s} {b})")
token = b.get("accessToken")
check("token presente", bool(token))

print("== carrinho: pizza M margherita + 2 refri lata ==")
s, b = req("POST", "/api/cart/items",
           {"storeId": "centro", "kind": "pizza", "flavorIds": ["margherita"],
            "size": "M", "quantity": 1}, token)
check("add pizza 201", s == 201, f"({s} {b})")
s, b = req("POST", "/api/cart/items",
           {"storeId": "centro", "kind": "product", "productId": "refrigerante-lata",
            "quantity": 2}, token)
check("add produto 201", s == 201, f"({s} {b})")

print("== preview pickup ==")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
check("preview 200", s == 200, f"({s} {p})")
check("subtotal 61.90", p.get("subtotal") == 61.90, f"({p.get('subtotal')})")
check("frete pickup 0", p.get("deliveryFee") == 0, f"({p.get('deliveryFee')})")
check("total 61.90", p.get("total") == 61.90)
check("eta pickup 25", p.get("etaMinutes") == 25 and p.get("etaLabel") == "25 min")
check("canCheckout true", p.get("canCheckout") is True)
check("item descricao", p["items"][0]["description"] == "Pizza M Margherita")

print("== preview delivery sem endereco -> address_required ==")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "paymentMethod": "pix"}, token)
codes = [x["code"] for x in p.get("blocked", [])]
check("blocked address_required", "address_required" in codes, f"({codes})")
check("canCheckout false", p.get("canCheckout") is False)

print("== endereco perto (coords da loja) -> frete 5 ==")
s, a = req("POST", "/api/account/addresses",
           {"label": "Casa", "street": "Rua das Flores, 100", "number": "100",
            "city": "São Paulo", "state": "SP", "zipCode": "01000-000",
            "latitude": -23.5505, "longitude": -46.6333}, token)
check("endereco 201", s == 201, f"({s} {a})")
addr_id = a["id"]
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix"}, token)
check("frete zona 1 = 5.00", p.get("deliveryFee") == 5.00, f"({p.get('deliveryFee')})")
check("total delivery 66.90", p.get("total") == 66.90, f"({p.get('total')})")
check("eta delivery 50/40-60", p.get("etaMinutes") == 50 and p.get("etaLabel") == "40–60 min")

print("== endereco longe -> out_of_delivery_area ==")
s, a2 = req("POST", "/api/account/addresses",
            {"label": "Longe", "street": "Rua Distante, 1", "city": "São Paulo",
             "state": "SP", "zipCode": "01000-000",
             "latitude": -23.6500, "longitude": -46.7500}, token)
addr_far = a2["id"]
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_far, "paymentMethod": "pix"}, token)
codes = [x["code"] for x in p.get("blocked", [])]
check("blocked out_of_delivery_area", "out_of_delivery_area" in codes, f"({codes})")

print("== create pix -> 201 awaiting_payment + qr/copia-e-cola/expiracao ==")
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix"}, token)
check("create pix 201", s == 201, f"({s} {o})")
check("status awaiting_payment", o.get("status") == "awaiting_payment")
check("number formato AAAAMMDD-NNNN",
      len(o.get("number", "")) == 13 and o["number"][8] == "-")
pay = o.get("payment", {})
check("pix qr presente", bool(pay.get("pixQrCode")))
check("pix copia-e-cola presente", bool(pay.get("pixCopyPaste")))
check("pix expiracao presente", bool(pay.get("pixExpiresAt")))
check("pix paymentId fake-", str(pay.get("paymentId", "")).startswith("fake-"))
pix_order_id, pix_payment_id = o["orderId"], pay["paymentId"]

print("== carrinho consumido apos create ==")
s, cart = req("GET", "/api/cart", token=token)
check("carrinho vazio", cart.get("items") == [], f"({cart})")

print("== webhook: assinatura invalida -> 401, pedido segue aguardando ==")
s, w = req("POST", "/api/payments/mercadopago/webhook",
           {"action": "payment.updated", "type": "payment", "data": {"id": pix_payment_id}},
           headers={"x-signature": "ts=1,v1=assinatura-falsa", "x-request-id": "smoke-req-1"})
check("webhook 401", s == 401, f"({s} {w})")
s, o2 = req("GET", f"/api/orders/{pix_order_id}", token=token)
check("pedido ainda awaiting_payment", o2.get("status") == "awaiting_payment")

print("== webhook: assinatura valida -> 200 confirmed ==")
ts = "1764960000"
sig = f"ts={ts},v1={sign(pix_payment_id, ts)}"
s, w = req("POST", "/api/payments/mercadopago/webhook",
           {"action": "payment.updated", "type": "payment", "data": {"id": pix_payment_id}},
           headers={"x-signature": sig, "x-request-id": "smoke-req-1"})
check("webhook 200", s == 200, f"({s} {w})")
check("webhook status confirmed", w.get("status") == "confirmed", f"({w})")
s, o2 = req("GET", f"/api/orders/{pix_order_id}", token=token)
check("pedido confirmed apos webhook", o2.get("status") == "confirmed")
check("pagamento approved", o2["payment"]["status"] == "approved")

print("== webhook: replay do mesmo payment id -> 200 already_processed ==")
s, w = req("POST", "/api/payments/mercadopago/webhook",
           {"action": "payment.updated", "type": "payment", "data": {"id": pix_payment_id}},
           headers={"x-signature": sig, "x-request-id": "smoke-req-1"})
check("replay 200", s == 200, f"({s} {w})")
check("replay already_processed", w.get("status") == "already_processed", f"({w})")

print("== webhook: payload sem data.id -> 400 ==")
s, w = req("POST", "/api/payments/mercadopago/webhook", {"type": "payment"})
check("payload invalido 400", s == 400, f"({s} {w})")

print("== create dinheiro na entrega -> 201 confirmed com troco ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "pizza", "flavorIds": ["calabresa"],
     "size": "M", "quantity": 1}, token)
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "cash_on_delivery",
            "changeFor": 100.00}, token)
check("create dinheiro 201", s == 201, f"({s} {o})")
check("dinheiro confirmed", o.get("status") == "confirmed")
check("troco 100", o["payment"].get("changeFor") == 100.00)
cash_order_id = o["orderId"]

print("== create cartao na maquininha -> 201 confirmed ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "pizza", "flavorIds": ["margherita"],
     "size": "M", "quantity": 1}, token)
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "card_on_delivery"}, token)
check("create maquininha 201", s == 201, f"({s} {o})")
check("maquininha confirmed", o.get("status") == "confirmed")

print("== create cartao online tok_rejected -> 201, pagamento rejected, pedido aguardando ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "pizza", "flavorIds": ["margherita"],
     "size": "M", "quantity": 1}, token)
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "card", "cardToken": "tok_rejected"},
           token)
check("create card rejeitado 201", s == 201, f"({s} {o})")
check("pagamento rejected", o["payment"].get("status") == "rejected")
check("pedido awaiting_payment", o.get("status") == "awaiting_payment")

print("== create cartao sem token -> 400 ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "pizza", "flavorIds": ["margherita"],
     "size": "M", "quantity": 1}, token)
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "card"}, token)
check("card sem token 400", s == 400 and o.get("error") == "missing_card_token",
      f"({s} {o})")
req("DELETE", "/api/cart", token=token)

print("== carrinho vazio -> 400 empty_cart ==")
req("DELETE", "/api/cart", token=token)
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
check("vazio 400", s == 400 and o.get("error") == "empty_cart", f"({s} {o})")

print("== abaixo do minimo -> preview bloqueia, create 400 ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "product", "productId": "agua", "quantity": 1}, token)
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
codes = [x["code"] for x in p.get("blocked", [])]
check("preview below_min_order", "below_min_order" in codes, f"({codes})")
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
check("create below_min_order 400", s == 400 and o.get("error") == "checkout_blocked",
      f"({s} {o})")
req("DELETE", "/api/cart", token=token)

print("== item 86 -> preview bloqueia, create 400 ==")
req("POST", "/api/cart/items",
    {"storeId": "centro", "kind": "pizza", "flavorIds": ["calabresa"],
     "size": "M", "quantity": 1}, token)
s, b = req("POST", "/api/stores/centro/menu/calabresa/availability",
           {"available": False}, token)
check("pausar calabresa 200", s == 200, f"({s} {b})")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
codes = [x["code"] for x in p.get("blocked", [])]
check("preview item_unavailable", "item_unavailable" in codes, f"({codes})")
s, o = req("POST", "/api/checkout/orders",
           {"fulfillment": "pickup", "paymentMethod": "pix"}, token)
check("create item_unavailable 400", s == 400 and o.get("error") == "checkout_blocked",
      f"({s} {o})")
req("POST", "/api/stores/centro/menu/calabresa/availability",
    {"available": True}, token)
req("DELETE", "/api/cart", token=token)

print("== lista e detalhe de pedidos ==")
s, lst = req("GET", "/api/orders", token=token)
check("lista 200 com 4 pedidos", s == 200 and len(lst) == 4, f"({s} {len(lst) if isinstance(lst, list) else lst})")
s, det = req("GET", f"/api/orders/{cash_order_id}", token=token)
check("detalhe 200", s == 200 and det.get("status") == "confirmed")
check("detalhe tem item + pagamento", len(det.get("items", [])) == 1
      and det["payment"]["method"] == "cash_on_delivery")

print("== pedido de outro usuario -> 404 ==")
s, b = req("POST", "/api/account/register",
           {"name": "Outro", "email": "outro-s3@exemplo.com", "password": "Senha@123"})
token2 = b.get("accessToken")
s, det = req("GET", f"/api/orders/{cash_order_id}", token=token2)
check("outro usuario 404", s == 404, f"({s})")

print("== sem JWT -> 401 ==")
s, _ = req("POST", "/api/checkout/preview",
           {"fulfillment": "pickup", "paymentMethod": "pix"})
check("preview sem JWT 401", s == 401, f"({s})")

print(f"\nSMOKE S3: {PASS} PASS, {FAIL} FAIL")
if FAILURES:
    print("Falhas:", FAILURES)
sys.exit(1 if FAIL else 0)
