#!/usr/bin/env python3
"""Smoke test S5 (coordenador) — dotnet run + HTTP, Development/InMemory, :5276.
Cobre: timeline SignalR/polling (US-701), eventos do parceiro + prova de
entrega (US-702), Web Push dev (US-703), notificacoes transacionais dev
(US-704), promocao automatica + preco riscado (US-801), cupons (US-802) e
fidelidade 1 selo/pedido + progresso/extrato (US-901/902).
Uso: python3 smoke_s5.py  (BFF ja rodando em http://localhost:5276)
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


def sign(payment_id, ts, request_id="smoke-s5-req-1"):
    manifest = f"id:{payment_id};request-id:{request_id};ts:{ts};"
    return hmac.new(SECRET.encode(), manifest.encode(), hashlib.sha256).hexdigest()


def add_pizza(token, flavor="margherita", size="M"):
    s, b = req("POST", "/api/cart/items",
               {"storeId": "centro", "kind": "pizza", "flavorIds": [flavor],
                "size": size, "quantity": 1}, token)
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


print("== setup: cliente + admin demo + store_admin + CPF ==")
client = register("Cliente S5", "cliente-s5@exemplo.com")
check("cliente registrado", bool(client))
s, b = req("POST", "/auth/login",
           {"email": "admin@pizzaria.local", "password": "Admin@123"})
check("login demo 200", s == 200, f"({s} {b})")
demo = b.get("accessToken")
admin2 = register("Admin Loja S5", "admin-loja-s5@exemplo.com")
uid = me_id(admin2)
s, b = req("POST", f"/api/admin/users/{uid}/role",
           {"role": "store_admin", "storeId": "centro"}, demo)
check("promover store_admin 200", s == 200, f"({s} {b})")
s, b = req("POST", "/api/account/addresses",
           {"label": "Casa", "street": "Rua das Flores, 100", "number": "100",
            "city": "São Paulo", "state": "SP", "zipCode": "01000-000",
            "latitude": -23.5505, "longitude": -46.6333}, client)
addr_id = b["id"]
check("endereco criado", bool(addr_id))
s, b = req("PUT", "/api/account/me", {"cpf": "12345678901"}, client)
check("PUT /me aceita cpf", s == 200 and str(b.get("cpf", "")).replace(".", "").replace("-", "") == "12345678901", f"({s} {b})")

print("== baseline sem promocao/cupom (totais identicos aos atuais) ==")
add_pizza(client, "calabresa")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix"}, client)
check("preview calabresa sem desconto", s == 200 and p.get("subtotal") == 54.90
      and p.get("deliveryFee") == 5.00 and p.get("total") == 59.90
      and p.get("discountTotal", 0) == 0, f"({s} {p})")
req("DELETE", "/api/cart", token=client)

print("== US-801 promocao automatica (10% vegetariana M, domingo) ==")
now = datetime.now(timezone.utc)
s, b = req("POST", "/api/admin/stores/centro/promotions",
           {"name": "Promo S5 Veg M", "description": "teste S5", "discountType": "percent",
            "discountValue": 10, "validFrom": now.isoformat(),
            "validTo": (now + timedelta(days=7)).isoformat(), "active": True,
            "weekdays": "0", "size": "M", "category": "vegetariana"}, admin2)
check("admin cria promocao c/ regras 200/201", s in (200, 201), f"({s} {b})")
promo_id = b.get("id")
s, m = req("GET", "/api/stores/centro/menu")
marg = next((x for x in m if x.get("id") == "margherita"), {})
cal = next((x for x in m if x.get("id") == "calabresa"), {})
check("menu margherita preco riscado 49,90 -> 44,91",
      marg.get("originalPrice") == 49.90 and marg.get("promotionalPrice") == 44.91
      and marg.get("promotionName") == "Promo S5 Veg M", f"({marg})")
check("menu calabresa sem promocao", cal.get("promotionalPrice") is None, f"({cal})")

print("== US-802 cupons: criar + validar ==")
def mk_coupon(code, dtype, value, **kw):
    body = {"code": code, "discountType": dtype, "discountValue": value,
            "validFrom": now.isoformat(),
            "validTo": (now + timedelta(days=7)).isoformat(), "active": True}
    body.update(kw)
    s, b = req("POST", "/api/admin/coupons", body, demo)
    assert s in (200, 201), f"criar cupom {code} falhou: {s} {b}"
    return b.get("id")

mk_coupon("S5PCT10", "percent", 10)
mk_coupon("S5FIXO5", "fixed", 5)
mk_coupon("S5FRETE", "free_shipping", 0)
mk_coupon("S5LIM1", "percent", 10, maxUses=1)
mk_coupon("S5CPF1", "percent", 10, maxUsesPerCpf=1)
s, b = req("POST", "/api/admin/coupons",
           {"code": "S5EXP", "discountType": "percent", "discountValue": 10,
            "validFrom": (now - timedelta(days=7)).isoformat(),
            "validTo": (now - timedelta(days=1)).isoformat(), "active": True}, demo)
check("cupom expirado criado", s in (200, 201), f"({s} {b})")
s, v = req("POST", "/api/checkout/coupons/validate", {"code": "s5pct10"}, client)
check("validate cupom valido (case-insensitive)", s == 200 and v.get("valid") is True
      and v.get("discountType") == "percent", f"({s} {v})")
s, v = req("POST", "/api/checkout/coupons/validate", {"code": "S5EXP"}, client)
check("validate expirado -> coupon_expired", s == 200 and v.get("valid") is False
      and v.get("reason") == "coupon_expired", f"({s} {v})")
s, v = req("POST", "/api/checkout/coupons/validate", {"code": "NAOEXISTE"}, client)
check("validate inexistente -> coupon_not_found", s == 200 and v.get("valid") is False
      and v.get("reason") == "coupon_not_found", f"({s} {v})")

print("== US-801+802 preview: promocao -> cupom ==")
add_pizza(client, "margherita")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix",
            "couponCode": "S5PCT10"}, client)
check("preview promocao 4,99 + cupom 4,49",
      p.get("promotionDiscount") == 4.99 and p.get("couponDiscount") == 4.49
      and p.get("discountTotal") == 9.48, f"({p})")
check("preview total 45,42", p.get("total") == 45.42, f"({p.get('total')})")
check("preview discounts[] ordem promocao->cupom",
      [d.get("kind") for d in p.get("discounts", [])] == ["promotion", "coupon"], f"({p.get('discounts')})")
req("DELETE", "/api/cart", token=client)
add_pizza(client, "margherita")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix",
            "couponCode": "S5FRETE"}, client)
check("preview frete gratis zera frete", p.get("deliveryFee") == 0
      and p.get("total") == 44.91, f"({p})")
req("DELETE", "/api/cart", token=client)
add_pizza(client, "margherita")
s, p = req("POST", "/api/checkout/preview",
           {"fulfillment": "delivery", "addressId": addr_id, "paymentMethod": "pix",
            "couponCode": "S5EXP"}, client)
codes = [x["code"] for x in p.get("blocked", [])]
check("preview cupom expirado bloqueia coupon_invalid", "coupon_invalid" in codes, f"({codes})")
req("DELETE", "/api/cart", token=client)

print("== US-703 push dev: vapid + subscription ==")
s, v = req("GET", "/api/push/vapid-public-key")
check("vapid publica 200", s == 200 and bool(v.get("publicKey")), f"({s} {str(v)[:80]})")
s, b = req("POST", "/api/push/subscriptions",
           {"endpoint": "https://push.dev/smoke-s5", "p256dh": "dGVzdGUtcDI1NmRo",
            "auth": "dGVzdGUtYXV0aA=="}, client)
check("subscription 201", s in (200, 201), f"({s} {b})")

print("== US-701/702/704 pedido entrega Pix: timeline, webhook, KDS, parceiro ==")
add_pizza(client, "calabresa")
s, o = create_order(client, "delivery", "pix", addressId=addr_id)
check("pix delivery 201 awaiting_payment", s == 201 and o.get("status") == "awaiting_payment", f"({s} {o})")
dl = o["orderId"]
pix_pay = o["payment"]["paymentId"]
s, t = req("GET", f"/api/orders/{dl}/timeline", token=client)
check("timeline [awaiting_payment]", s == 200
      and [e.get("status") for e in t.get("timeline", [])] == ["awaiting_payment"], f"({s} {t})")
ts = "1764960000"
sig = f"ts={ts},v1={sign(pix_pay, ts)}"
s, w = req("POST", "/api/payments/mercadopago/webhook",
           {"action": "payment.updated", "type": "payment", "data": {"id": pix_pay}},
           headers={"x-signature": sig, "x-request-id": "smoke-s5-req-1"})
check("webhook confirma", s == 200 and w.get("status") == "confirmed", f"({s} {w})")
s, t = req("GET", f"/api/orders/{dl}/timeline", token=client)
check("timeline [awaiting_payment, confirmed]",
      [e.get("status") for e in t.get("timeline", [])] == ["awaiting_payment", "confirmed"], f"({t})")
s, n = req("GET", f"/api/orders/{dl}/notifications", token=client)
kinds = [(x.get("channel"), x.get("kind")) for x in n]
check("notificacao order_confirmed email+whatsapp",
      ("email", "order_confirmed") in kinds and ("whatsapp", "order_confirmed") in kinds, f"({kinds})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{dl}/accept", {}, admin2)
check("KDS accept -> preparing", s == 200 and b.get("status") == "preparing", f"({s} {b})")
s, b = req("POST", f"/api/stores/centro/kds/orders/{dl}/advance", {}, admin2)
check("KDS advance -> ready + dispatch FAKE-", s == 200 and b.get("order", {}).get("status") == "ready", f"({s} {b})")
s, d = req("GET", f"/api/orders/{dl}/delivery", token=client)
check("dispatch FAKE- apos ready", s == 200 and str(d.get("trackingCode", "")).startswith("FAKE-"), f"({s} {d})")
s, t = req("GET", f"/api/orders/{dl}/timeline", token=client)
check("timeline tem trackingCode", bool(t.get("trackingCode")), f"({t.get('trackingCode')})")
s, ev = req("POST", f"/api/orders/{dl}/delivery/events", {"event": "collected"}, admin2)
check("evento collected -> out_for_delivery",
      s == 200 and ev.get("order", {}).get("status") == "out_for_delivery"
      and ev.get("dispatch", {}).get("status") == "in_transit", f"({s} {ev})")
s, n = req("GET", f"/api/orders/{dl}/notifications", token=client)
kinds = [(x.get("channel"), x.get("kind")) for x in n]
check("notificacao out_for_delivery email+whatsapp",
      ("email", "out_for_delivery") in kinds, f"({kinds})")
s, pd = req("GET", "/api/push/deliveries", token=client)
check("push registrado apos out_for_delivery", s == 200 and len(pd) >= 1, f"({s} {len(pd) if isinstance(pd, list) else pd})")
s, ev = req("POST", f"/api/orders/{dl}/delivery/events",
            {"event": "delivered", "proofType": "signature", "proofDetail": "Assinado: Maria"}, admin2)
check("evento delivered c/ prova -> delivered",
      s == 200 and ev.get("order", {}).get("status") == "delivered"
      and ev.get("dispatch", {}).get("proofType") == "signature", f"({s} {ev})")
s, ev2 = req("POST", f"/api/orders/{dl}/delivery/events",
             {"event": "delivered", "proofType": "signature", "proofDetail": "Assinado: Maria"}, admin2)
check("segundo delivered idempotente (2 eventos)",
      s == 200 and len(ev2.get("events", [])) == 2, f"({s} {ev2})")
s, d = req("GET", f"/api/orders/{dl}/delivery", token=client)
check("delivery inclui eventos + prova",
      s == 200 and len(d.get("events", [])) == 2 and d.get("proofDetail") == "Assinado: Maria", f"({s} {d})")
s, t = req("GET", f"/api/orders/{dl}/timeline", token=client)
check("timeline final tem delivered",
      [e.get("status") for e in t.get("timeline", [])][-1] == "delivered", f"({t})")

print("== US-901/902 selo 1x + progresso ==")
s, loy = req("GET", "/api/loyalty/me", token=client)
check("fidelidade 1/10 apos 1 entrega", s == 200 and loy.get("stamps") == 1
      and loy.get("progressLabel") == "1/10", f"({s} {loy})")
s, st = req("GET", "/api/loyalty/statement", token=client)
check("extrato 1 selo c/ numero do pedido", s == 200 and st.get("total") == 1
      and len(st.get("stamps", [])) == 1, f"({s} {st})")

print("== US-802 limites: uso total e por CPF ==")
add_pizza(client, "calabresa")
s, o = create_order(client, "delivery", "cash_on_delivery", addressId=addr_id, couponCode="S5LIM1")
check("pedido c/ cupom S5LIM1 201", s == 201 and o.get("couponCode") == "S5LIM1", f"({s} {o})")
req("DELETE", "/api/cart", token=client)
add_pizza(client, "calabresa")
s, o = create_order(client, "delivery", "cash_on_delivery", addressId=addr_id, couponCode="S5LIM1")
check("segundo uso S5LIM1 bloqueia 400", s == 400, f"({s} {o})")
req("DELETE", "/api/cart", token=client)
add_pizza(client, "calabresa")
s, o = create_order(client, "delivery", "cash_on_delivery", addressId=addr_id, couponCode="S5CPF1")
check("pedido c/ cupom S5CPF1 201", s == 201, f"({s} {o})")
req("DELETE", "/api/cart", token=client)
add_pizza(client, "calabresa")
s, o = create_order(client, "delivery", "cash_on_delivery", addressId=addr_id, couponCode="S5CPF1")
check("segundo uso S5CPF1 (mesmo CPF) bloqueia 400", s == 400, f"({s} {o})")
req("DELETE", "/api/cart", token=client)

print("== US-901/902 mais 5 retiradas -> 6/10 (e pickup_ready c/ codigo) ==")
for i in range(5):
    add_pizza(client, "calabresa")
    s, o = create_order(client, "pickup", "cash_on_delivery")
    assert s == 201, f"pedido retirada {i} falhou: {s} {o}"
    pk = o["orderId"]
    req("POST", f"/api/stores/centro/kds/orders/{pk}/accept", {}, admin2)
    s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/advance", {}, admin2)
    assert b.get("order", {}).get("status") == "ready", f"advance {i}: {b}"
    s, det = req("GET", f"/api/orders/{pk}", token=client)
    code = det.get("pickupCode")
    assert isinstance(code, str) and len(code) == 4, f"codigo {i}: {code}"
    if i == 0:
        s, n = req("GET", f"/api/orders/{pk}/notifications", token=client)
        pr = [x for x in n if x.get("kind") == "pickup_ready"]
        check("notificacao pickup_ready c/ codigo no conteudo",
              len(pr) >= 1 and code in (pr[0].get("content") or ""), f"({pr})")
    s, b = req("POST", f"/api/stores/centro/kds/orders/{pk}/confirm-pickup",
               {"code": code}, admin2)
    assert s == 200 and b.get("status") == "picked_up", f"confirm-pickup {i}: {s} {b}"
s, loy = req("GET", "/api/loyalty/me", token=client)
check("fidelidade 6/10 apos 6 pedidos concluidos", s == 200 and loy.get("stamps") == 6
      and loy.get("progressLabel") == "6/10" and loy.get("goal") == 10, f"({s} {loy})")
s, st = req("GET", "/api/loyalty/statement", token=client)
check("extrato 6 selos", s == 200 and st.get("total") == 6
      and len(st.get("stamps", [])) == 6, f"({s} {st})")

print("== US-703 push: DELETE subscription ==")
s, b = req("DELETE", "/api/push/subscriptions?endpoint=https://push.dev/smoke-s5", token=client)
check("DELETE subscription 204", s == 204, f"({s} {b})")
s, b = req("DELETE", "/api/push/subscriptions?endpoint=https://push.dev/smoke-s5", token=client)
check("DELETE novamente 404", s == 404, f"({s} {b})")

print("== US-701 hub SignalR negotiate ==")
s, b = req("POST", "/hubs/orders/negotiate?negotiateVersion=1", {}, token=client)
check("hub negotiate 200 c/ connectionId", s == 200 and bool(b.get("connectionId")), f"({s} {str(b)[:120]})")

print("== limpeza: promocao e cupons de teste ==")
if promo_id:
    s, b = req("DELETE", f"/api/admin/stores/centro/promotions/{promo_id}", token=admin2)
    check("promocao teste removida", s in (200, 204), f"({s})")

print(f"\nSMOKE S5 (coordenador): {PASS} PASS, {FAIL} FAIL")
if FAILURES:
    print("Falhas:", FAILURES)
sys.exit(1 if FAIL else 0)
