"""総合テスト（totalflow）のケース定義と期待値計算。

製品コードを参照せず、業務上の規則だけから期待値を計算する（仕様書 §3）。
  python build_cases.py   cases.json を作り直し、仕様書の表（totalflow の印の間）を差し替える
"""
import calendar, copy, datetime as dt, json, pathlib, re

HERE = pathlib.Path(__file__).parent
SPEC = HERE.parent / "2026-12-24_総合テスト仕様書_伝票・在庫・掛・請求支払.md"
RATE = {0: 0, 1: 10, 2: 8, 3: 0}  # 税区分→税率(2019/10/01以降)
P = "UATVM-TF-"

# ---------------- マスタ ----------------
# 商品: 記号 → ブランド, アイテム, 税区分, 上代, 原価, 在庫管理
SHOHIN = {
    "A": ("B1", "I1", 1, 19800, 7920, 1), "B": ("B2", "I2", 1, 12100, 4840, 1), "C": ("B3", "I3", 2, 2158, 863, 1),
    "D": ("B4", "I4", 3, 5500, 2200, 1), "E": ("B1", "I2", 2, 3000, 1200, 1), "F": ("B2", "I1", 1, 880, 300, 0),
    "G": ("B3", "I1", 1, 9999, 5999, 1), "H": ("B4", "I3", 1, 1333, 667, 1),
    "N": ("B4", "I1", 0, 3000, 1200, 1),
}
SHOHIN_NAME = {"A": "ジャケット 10%", "B": "パンツ 10%", "C": "食品ギフト 8%", "D": "商品券 0%", "E": "飲料 8%", "F": "在庫管理外品 10%", "G": "シャツ 10%", "H": "小物 10%", "N": "非課税品"}
SKUS = [s + n for s in SHOHIN for n in ("1", "2")]  # 1=色1/サイズ1, 2=色2/サイズ2
PLACES = {"W1": 0, "W2": 0, "W9": 0, "S1": 6, "S2": 3, "S9": 6}  # 店種
R4, UP, DOWN = 0, 1, 2
# 締日1〜3, 税計算単位(0請求/1伝票), 端数, 入金月, 入金日
TOKUI = {
    "T1": ((99, 0, 0), 0, DOWN, 1, 99), "T2": ((99, 0, 0), 1, R4, 1, 99), "T3": ((10, 20, 99), 0, UP, 1, 10),
    "T4": ((20, 0, 0), 1, DOWN, 4, 30), "T5": ((0, 0, 0), 0, R4, 1, 0),
    "T6": ((99, 0, 0), 0, DOWN, 1, 99), "T7": ((99, 0, 0), 1, R4, 1, 99), "T8": ((99, 0, 0), 0, DOWN, 1, 99),
    "T9": ((99, 0, 0), 1, R4, 1, 99),
}
SHIIRE = {
    "V1": ((99, 0, 0), 0, DOWN, 1, 99), "V2": ((20, 0, 0), 1, R4, 2, 15), "V3": ((10, 20, 99), 0, UP, 0, 25),
    "V6": ((99, 0, 0), 0, DOWN, 1, 99), "V7": ((99, 0, 0), 1, R4, 1, 99), "V9": ((99, 0, 0), 0, DOWN, 1, 99),
}
MATERIAL = {"M1": 1, "M2": 2}  # 生地・付属 → 税区分
TORI = {**TOKUI, **SHIIRE}

steps = []


def L(sku, su, tanka=None, kin=None):
    """明細1行。tanka 省略は原価、kin 指定は金額の直接入力（単価0）"""
    return {"sku": sku, "su": su, "tanka": tanka if tanka is not None else (0 if kin is not None else SHOHIN[sku[0]][4]), "kin": kin}


def S(id, phase, kind, day, what, lines=None, op="insert", **kw):
    steps.append({"id": id, "phase": phase, "kind": kind, "day": day, "what": what, "op": op, "lines": lines or [], **kw})


def K(*pairs):
    return [{"kin": k, "amount": a} for k, a in pairs]


# ---------------- 伝票（上から順に入力する） ----------------
# F1 受注・発注（在庫・掛は動かない）
S("SO1", "F1", "juchu", "20261002", "受注・関連なし・4ブランド", [L("A1", 6, 11880), L("B1", 5, 7260), L("C1", 12, 1295), L("H2", 9, 799)], tori="T1", soko="W1")
S("SO2", "F1", "juchu", "20261002", "受注・分納と超過出荷用", [L("A2", 4, 11880), L("D1", 3, 5500), L("G1", 5, 5999)], tori="T3", soko="W1")
S("SO3", "F1", "juchu", "20261003", "追加受注(11)", [L("B2", 3, 7260), L("E1", 2, 3000)], tori="T2", soko="W1", kubun=11)
S("SO4", "F1", "juchu", "20261003", "受注・他の得意先から参照される", [L("H1", 2, 800)], tori="T1", soko="W1")
S("PO1", "F1", "hachu", "20261001", "発注・関連なし・4ブランド", [L("A1", 30), L("A2", 30), L("B1", 25), L("C1", 40), L("D1", 20), L("H2", 30)], tori="V1", soko="W1")
S("PO2", "F1", "hachu", "20261001", "追加発注(11)", [L("B2", 20), L("G1", 20), L("G2", 10), L("C1", 5, 861)], tori="V2", soko="W1", kubun=11)
# F2 仕入
S("PU1", "F2", "shiire", "20261005", "仕入・関連あり・分納1回目", [L("A1", 30), L("A2", 10), L("B1", 25), L("C1", 40)], tori="V1", soko="W1", rel="PO1")
S("PU2", "F2", "shiire", "20261008", "仕入・関連あり・分納2回目で全納", [L("A2", 20), L("D1", 20), L("H2", 30)], tori="V1", soko="W1", rel="PO1")
S("PU3", "F2", "shiire", "20261010", "仕入・関連なし・税4種混在・10日締の当日", [L("C2", 13, 861), L("E1", 15), L("D2", 7), L("H1", 21, 663), L("F1", 11)], tori="V3", soko="W1")
S("PU4", "F2", "shiire", "20261011", "仕入・関連なし・10日締の翌日", [L("C2", 7, 859), L("H1", 13, 661)], tori="V3", soko="W2")
S("PU5", "F2", "shiire", "20261015", "仕入・関連あり・1SKUだけ超過入荷", [L("B2", 20), L("G1", 21), L("G2", 10), L("C1", 5, 861)], tori="V2", soko="W1", rel="PO2")
S("PR1", "F2", "shiire", "20261016", "仕入返品・関連あり（完了後）", [L("A1", 2), L("C1", 3)], tori="V1", soko="W1", kubun=20, rel="PO1")
S("PR2", "F2", "shiire", "20261020", "仕入返品・関連なし・20日締の当日", [L("G2", 3), L("B2", 1), L("C1", 1, 861)], tori="V2", soko="W1", kubun=20)
S("PU6", "F2", "shiire", "20261021", "仕入・20日締の翌日（翌月分）", [L("H1", 7, 659), L("C2", 3, 857)], tori="V2", soko="W2")
S("PN1", "F2", "shiire", "20261025", "仕入値引・数量0で金額だけ・10%と8%", [L("A1", 0, kin=3001), L("C1", 0, kin=503)], tori="V1", soko="W1", kubun=30)
S("PS1", "F2", "shiire", "20261027", "消化仕入（在庫は動かない）", [L("G1", 4), L("A2", 1), L("C1", 2)], tori="V1", soko="W2", kubun=15)
S("PS2", "F2", "shiire", "20261028", "消化仕入返品（在庫は動かない）", [L("G1", 1)], tori="V1", soko="W2", kubun=25)
S("PU7", "F2", "shiire", "20261012", "仕入・支払対象外（在庫だけ動く）", [L("B1", 2), L("D2", 1)], tori="V1", soko="W2", isPay=0)
S("PU8", "F2", "shiire", "20261031", "仕入・掛計上日だけ翌月", [L("A1", 5), L("E2", 6)], tori="V1", soko="W1", kake="20261101")
# F3 出荷売上
S("SA1", "F3", "uriage", "20261006", "売上・関連あり・分納1回目", [L("A1", 6, 11880), L("B1", 2, 7260), L("C1", 7, 1295)], tori="T1", soko="W1", rel="SO1")
S("SA2", "F3", "uriage", "20261009", "売上・関連あり・分納2回目で全納", [L("B1", 3, 7260), L("C1", 5, 1295), L("H2", 9, 799)], tori="T1", soko="W1", rel="SO1")
S("SA3", "F3", "uriage", "20261010", "売上・関連あり・10日締の当日・税混在", [L("A2", 2, 11883), L("D1", 3, 5500), L("C2", 3, 1297)], tori="T3", soko="W1", rel="SO2")
S("SA4", "F3", "uriage", "20261011", "売上・関連なし・10日締の翌日", [L("H1", 7, 797), L("C2", 1, 1291), L("E1", 1, 3000)], tori="T3", soko="W1")
S("SA5", "F3", "uriage", "20261020", "売上・関連あり・1SKU超過で完了・20日締の当日", [L("A2", 2, 11881), L("G1", 6, 5999)], tori="T3", soko="W1", rel="SO2")
S("SA6", "F3", "uriage", "20261021", "セール売上(11)・関連なし・20日締の翌日", [L("G1", 1, 4999), L("H1", 3, 533), L("C2", 3, 1079)], tori="T3", soko="W1", kubun=11)
S("SA7", "F3", "uriage", "20261020", "売上・20日締の当日・伝票単位", [L("B2", 1, 7265), L("C1", 3, 1299), L("H2", 3, 799)], tori="T4", soko="W1")
S("SA8", "F3", "uriage", "20261020", "売上・伝票日は20日、掛計上日は21日", [L("H2", 1, 1009), L("C1", 1, 1007)], tori="T4", soko="W1", kake="20261021")
S("SA9", "F3", "uriage", "20261031", "売上・関連あり・追加受注を全納・税4種", [L("B2", 3, 7265), L("E1", 2, 3000), L("C1", 1, 1206), L("D1", 1, 5500), L("F1", 2, 885)], tori="T2", soko="W1", rel="SO3")
S("SR1", "F3", "uriage", "20261022", "売上返品・関連あり（完了後）", [L("A1", 1, 11880), L("C1", 2, 1295)], tori="T1", soko="W1", kubun=20, rel="SO1")
S("SR2", "F3", "uriage", "20261023", "売上返品・関連なし・倉庫違い", [L("B2", 1, 7265), L("H1", 1, 805), L("C2", 1, 1206)], tori="T2", soko="W2", kubun=20)
S("SR3", "F3", "uriage", "20261031", "セール返品(21)", [L("G1", 1, 4999), L("C2", 1, 1079)], tori="T3", soko="W1", kubun=21)
S("SN1", "F3", "uriage", "20261025", "売上値引・数量0で金額だけ・10%と8%", [L("A1", 0, kin=2005), L("C1", 0, kin=307)], tori="T1", soko="W1", kubun=30)
S("SP1", "F3", "uriage", "20261026", "売上・請求対象外（在庫だけ動く）", [L("A2", 1, 11880), L("G2", 1, 5999)], tori="T1", soko="W1", isPay=0)
S("SX1", "F3", "uriage", "20261031", "売上・締日未設定の得意先（自社締日を使う）・10%と8%", [L("H2", 1, 1005), L("G2", 1, 6004), L("C2", 1, 1013)], tori="T5", soko="W1")
S("SX2", "F3", "uriage", "20261101", "同・月初（翌月分）", [L("H2", 2, 1005)], tori="T5", soko="W1")
S("SX3", "F3", "uriage", "20190930", "改定前の伝票日・掛計上日は10月（改定前8%と軽減8%）", [L("H1", 1, 1006), L("A2", 1, 11886), L("C1", 3, 1009)], tori="T5", soko="W1", kake="20261031")
S("SX4", "F3", "uriage", "20190930", "同・伝票単位", [L("H1", 1, 1006), L("C1", 1, 1006)], tori="T2", soko="W1", kake="20261031")
S("SA10", "F3", "uriage", "20261105", "売上・11月の10日締分", [L("A1", 1, 11885), L("C2", 2, 1293)], tori="T3", soko="W1")
S("SA11", "F3", "uriage", "20261030", "売上・10%と8%の端数が別々に丸まる・同じ税区分が複数行", [L("H1", 1, 1002), L("H2", 1, 1003), L("C1", 1, 1003), L("C2", 1, 1004)], tori="T2", soko="W1")
S("SR4", "F3", "uriage", "20261019", "8%だけの返品（10%は売上だけ）", [L("C1", 4, 1299)], tori="T4", soko="W1", kubun=20)
S("SR5", "F3", "uriage", "20261104", "売上返品・10%と8%・切上の得意先", [L("H1", 1, 797), L("C2", 3, 1291)], tori="T3", soko="W1", kubun=20)
# F4 店舗・移動・調整
S("MO1", "F4", "idoOut", "20261013", "積送・関連の元・3ブランド", [L("A1", 5), L("B1", 6), L("C1", 8)], soko="W1", ido="S1")
S("MO2", "F4", "idoOut", "20261013", "積送・全量受入用", [L("G1", 4), L("H2", 5), L("E1", 3), L("C1", 2)], soko="W1", ido="S2")
S("MI1", "F4", "idoIn", "20261014", "移動受・関連あり・一部だけ受入", [L("A1", 5), L("B1", 4), L("C1", 7)], soko="W1", ido="S1", rel="MO1")
S("MI2", "F4", "idoIn", "20261014", "移動受・関連あり・全量", [L("G1", 4), L("H2", 5), L("E1", 3), L("C1", 2)], soko="W1", ido="S2", rel="MO2")
S("MI3", "F4", "idoIn", "20261101", "移動受・関連なし・残りを翌月に受入", [L("B1", 1), L("C1", 1)], soko="W1", ido="S1")
S("MJ1", "F4", "ido", "20261017", "即時移動", [L("D1", 4), L("A2", 3)], soko="W1", ido="W2")
S("MJ2", "F4", "ido", "20261018", "即時移動・−数量と＋数量の混在", [L("D1", -1), L("A2", 1)], soko="W1", ido="W2")
S("TS1", "F4", "tenuri", "20261015", "店舗売上・3ブランド・税2種", [L("A1", 2, 19800), L("B1", 1, 12100), L("C1", 3, 2158)], tori="S1")
S("TR1", "F4", "tenuri", "20261016", "店舗返品", [L("A1", 1, 19800), L("C1", 1, 2158)], tori="S1", kubun=20)
S("TS2", "F4", "tenuri", "20261019", "社販(14)", [L("G1", 1, 6999), L("E1", 1, 2100)], tori="S2", kubun=14)
S("TR2", "F4", "tenuri", "20261024", "社販返品(24)", [L("G1", 1, 6999)], tori="S2", kubun=24)
S("TS3", "F4", "tenuri", "20261101", "店舗売上・翌月", [L("H2", 2, 1333), L("G1", 1, 9999), L("C1", 1, 2161)], tori="S2")
S("AD1", "F4", "chosei", "20261029", "在庫強制調整・増", [L("C1", 2), L("H1", 1)], soko="W1", reason="10")
S("AD2", "F4", "chosei", "20261030", "在庫強制調整・減", [L("A2", 1), L("G1", 2)], soko="W1", reason="20")
# F5 生地付属・入金・支払
S("MA1", "F5", "material", "20261018", "生地・付属仕入・税2種", [L("M1", 33, 457), L("M2", 7, 129)], tori="V1")
S("MR1", "F5", "material", "20261019", "生地・付属返品・税2種", [L("M1", 3, 457), L("M2", 1, 129)], tori="V1", kubun=20)
S("MN1", "F5", "material", "20261019", "生地・付属値引・金額だけ", [L("M1", 0, kin=205)], tori="V1", kubun=30)
S("NY1", "F5", "nyukin", "20261030", "入金・現金と手数料", tori="T1", kins=K(("01", 100000), ("02", 660)))
S("NY2", "F5", "nyukin", "20261010", "入金・手形と相殺・10日締の当日", tori="T3", kins=K(("03", 20000), ("04", 3000)))
S("NY3", "F5", "nyukin", "20261011", "入金・その他・10日締の翌日", tori="T3", kins=K(("05", 1234)))
S("NY4", "F5", "nyukin", "20261031", "入金取消（−金額）と再入金", tori="T2", kins=K(("01", -5000), ("01", 7000), ("02", -110)))
S("NY5", "F5", "nyukin", "20261021", "過入金・当月売上より多い", tori="T4", kins=K(("01", 50000)))
S("SH1", "F5", "shiharai", "20261031", "支払・5金種", tori="V1", kins=K(("01", 200000), ("02", 880), ("03", 50000), ("04", 4000), ("05", 77)))
S("SH2", "F5", "shiharai", "20261020", "支払・20日締の当日", tori="V2", kins=K(("01", 30000)))
S("SH3", "F5", "shiharai", "20261021", "支払取消（−金額）・20日締の翌日", tori="V2", kins=K(("01", -1000)))
# F6 訂正・削除
S("SA4u", "F6", "uriage", "20261010", "売上訂正・数量増、日付を10日締の当日へ", [L("H1", 9, 797), L("C2", 1, 1291), L("E1", 1, 3000)], op="update", target="SA4", kake="20261010")
S("PU6u", "F6", "shiire", "20261020", "仕入訂正・区分を返品へ変え、20日締の当日へ", [L("H1", 7, 659), L("C2", 3, 857)], op="update", target="PU6", kubun=20, kake="20261020")
S("SA2d", "F6", "uriage", "20261009", "関連ありの売上を削除（受注は完了のまま）", op="delete", target="SA2")
S("TS1u", "F6", "tenuri", "20261015", "店舗売上訂正・1行削除と数量変更", [L("A1", 1, 19800), L("C1", 3, 2158)], op="update", target="TS1")
S("NY1u", "F6", "nyukin", "20261031", "入金訂正・金種変更", op="update", target="NY1", kins=K(("03", 100000), ("02", 660)))
S("AD3", "F6", "ido", "20261017", "即時移動を削除", op="delete", target="MJ1")
# F7 符号が混ざる伝票(GM)と判断が必要な伝票（専用の取引先・W9 に隔離）
S("GM1", "F7", "uriage", "20261024", "売上・−数量だけ", [L("A1", -2, 11880), L("C1", -3, 1295)], tori="T6", soko="W9")
S("GM2", "F7", "uriage", "20261024", "売上・＋と−の混在（合計は＋）", [L("A1", 3, 11880), L("B1", -1, 7260), L("C1", 5, 1295)], tori="T6", soko="W9")
S("GM3", "F7", "uriage", "20261024", "売上・＋と−で合計0", [L("H1", 2, 800), L("H1", -2, 800)], tori="T6", soko="W9")
S("GM4", "F7", "uriage", "20261025", "売上返品・−数量（返品の取消）", [L("B1", -1, 7260)], tori="T6", soko="W9", kubun=20)
S("GM5", "F7", "shiire", "20261024", "仕入・−数量だけ", [L("A1", -3), L("C1", -4)], tori="V6", soko="W9")
S("GM6", "F7", "shiire", "20261024", "仕入・＋と−の混在", [L("G1", 5), L("H1", -4)], tori="V6", soko="W9")
S("GM7", "F7", "tenuri", "20261024", "店舗売上・−数量で合計が−", [L("B1", -1, 12100), L("C1", 2, 2158)], tori="S9")
S("GM9", "F7", "tenuri", "20261024", "店舗売上・＋と−の混在（交換）・10%と8%", [L("A1", 1, 19800), L("B1", -1, 12100), L("C1", -1, 2158), L("E1", 2, 3000)], tori="S9")
S("GM8", "F7", "material", "20261024", "生地・付属仕入・−数量", [L("M1", -5, 457)], tori="V6")
S("GT1", "F7", "uriage", "20261031", "売上・消費税(99)で税額だけ", [L("", 0, kin=100)], tori="T7", soko="W9", kubun=99, tag="G-02")
S("GT2", "F7", "uriage", "20261031", "売上・消費税(99)・−金額", [L("", 0, kin=-30)], tori="T7", soko="W9", kubun=99, tag="G-02")
S("GT3", "F7", "shiire", "20261031", "仕入・消費税(99)で税額だけ", [L("", 0, kin=57)], tori="V7", soko="W9", kubun=99, tag="G-02")
S("GT4", "F7", "material", "20261031", "生地・付属・消費税(99)", [L("", 0, kin=209)], tori="V7", kubun=99, tag="G-02")
S("GN1", "F7", "uriage", "20261028", "売上値引に商品と数量を入れる", [L("D2", 2, 500)], tori="T8", soko="W9", kubun=30, tag="G-03")
S("GZ1", "F7", "uriage", "20261028", "商品なしの明細に数量を入れる（送料など）", [L("", 1, 550)], tori="T8", soko="W9", tag="G-04")
S("GE1", "F7", "uriage", "20261029", "関連Noが別の得意先の受注", [L("H1", 2, 800)], tori="T8", soko="W9", rel="SO4", tag="G-05")
S("GE2", "F7", "uriage", "20261029", "関連Noが存在しない番号", [L("H1", 1, 800)], tori="T8", soko="W9", relNo=999999999, tag="G-05")
S("GF1", "F7", "uriage", "20261031", "売上・非課税品と10%と8%の混在", [L("N1", 2, 3000), L("H1", 1, 1005), L("C1", 1, 1006)], tori="T9", soko="W9")
S("GF2", "F7", "shiire", "20261031", "仕入・非課税品と10%と8%の混在", [L("N1", 5), L("H1", 3), L("C1", 3)], tori="V9", soko="W9")
S("GF3", "F7", "material", "20261031", "生地・付属仕入・支払対象外", [L("M1", 10, 457)], tori="V9", isPay=0)
# F8 締め後の訂正（請求計算の後に入れ、再計算で反映させる）
S("SA9u", "F8", "uriage", "20261031", "請求計算後の訂正・数量増", [L("B2", 4, 7265), L("E1", 2, 3000), L("C1", 1, 1206), L("D1", 1, 5500), L("F1", 2, 885)], op="update", target="SA9", rel="SO3")

PHASES = {"F1": "受注・発注", "F2": "仕入", "F3": "出荷売上", "F4": "店舗売上・移動・在庫調整", "F5": "生地付属・入金・支払", "F6": "訂正・削除",
          "F7": "−数量の伝票と判断が必要な伝票", "F8": "請求計算後の訂正"}
KIND = {"juchu": "受注入力", "hachu": "発注入力", "shiire": "商品仕入入力", "uriage": "出荷・売上入力", "tenuri": "店舗売上入力", "idoOut": "移動入力(積送)", "idoIn": "移動受入力",
        "ido": "移動入力(即時)", "chosei": "在庫強制調整入力", "material": "生地・付属仕入入力", "nyukin": "入金入力", "shiharai": "支払入力"}
BILLS = [("202610", 10), ("202610", 20), ("202610", 99), ("202611", 10), ("202611", 20), ("202611", 99)]


# ---------------- 計算規則 ----------------
def sign(kubun):
    return -1 if 20 <= kubun <= 39 else 1


def rate(tax, day):
    return 8 if tax == 1 and day < "20191001" else RATE[tax]


def round_tax(raw, how):
    """raw = 金額×税率。端数処理は絶対値に対して行い符号を戻す"""
    q, r = divmod(abs(raw), 100)
    q += (how == UP and r > 0) or (how == R4 and r >= 50)
    return -q if raw < 0 else int(q)


def tax_of(kind, sku):
    if not sku:
        return 1
    return MATERIAL[sku] if kind == "material" else SHOHIN[sku[0]][2]


def slip(st, asis):
    """伝票ヘッダの期待値。asis=True は現行コードの計算（区分99の金額にも課税する）"""
    kind, kubun, day = st["kind"], st["kubun"], st["day"]
    kins = [l["kin"] if l["kin"] is not None else l["su"] * l["tanka"] for l in st["lines"]]
    out = {"su": sum(l["su"] for l in st["lines"]), "kin": sum(kins)}
    if kind in ("idoOut", "idoIn", "ido", "chosei"):
        return out
    unit, how = (1, R4) if kind == "tenuri" else TORI[st["tori"]][1:3]
    if kind in ("juchu", "hachu"):
        unit = 1
    taxable = [0, 0, 0]
    if kubun != 99 or asis:  # 区分99の金額は税額そのものなので、課税対象にしない
        for l, k in zip(st["lines"], kins):
            t = tax_of(kind, l["sku"])
            if t:
                taxable[t - 1] += k
    tax = [round_tax(taxable[i] * rate(i + 1, day), how) if unit else 0 for i in range(3)]
    return {**out, "taxable": taxable, "tax": tax, "total": out["kin"] + sum(tax), "flag": sign(kubun), **({"isPay": st["isPay"]} if kind in ("uriage", "shiire", "material") else {})}


def stock(slips, asis):
    """場所×SKU の在庫（月別）と積送"""
    qty, transit = {}, {}

    def add(d, place, sku, month, su):
        d.setdefault(place + "/" + (sku or "-"), {}).setdefault(month, 0)
        d[place + "/" + (sku or "-")][month] += su

    for s in slips:
        if s["kind"] in ("juchu", "hachu", "material", "nyukin", "shiharai"):
            continue
        for l in s["lines"]:
            su, m, k = l["su"], s["day"][:6], s["kind"]
            if not su or (l["sku"] and not SHOHIN[l["sku"][0]][5]):
                continue  # 在庫管理しない商品は在庫を持たない
            if not asis and (not l["sku"] or 30 <= s["kubun"] <= 39):
                continue  # 値引・商品なしの明細は在庫を動かさない
            if k == "shiire" and s["kubun"] not in (15, 25):
                add(qty, s["soko"], l["sku"], m, su * sign(s["kubun"]))
            elif k in ("uriage", "tenuri"):
                add(qty, s["soko"], l["sku"], m, -su * sign(s["kubun"]))
            elif k == "chosei":
                add(qty, s["soko"], l["sku"], m, su)
            elif k in ("ido", "idoOut"):
                add(qty, s["soko"], l["sku"], m, -su)
                add(qty if k == "ido" else transit, s["ido"], l["sku"], m, su)
            elif k == "idoIn":
                add(qty, s["ido"], l["sku"], m, su)
                add(transit, s["ido"], l["sku"], m, -su)
    clean = lambda d: {k: v for k, v in ((k, {m: n for m, n in v.items() if n}) for k, v in sorted(d.items())) if v}
    return {"qty": clean(qty), "transit": clean(transit)}


def balance(slips, code, frm, to, asis):
    """取引先1件・掛計上日 frm〜to の残高"""
    unit, how = TORI[code][1:3]
    r = dict.fromkeys(("main", "henpin", "nebiki", "sonota"), 0)
    taxable, raw, tax = [0] * 3, [0] * 3, [0] * 3
    kins = dict.fromkeys(("01", "02", "03", "04", "05"), 0)
    for s in slips:
        if s.get("tori") != code or not frm <= s["kake"] <= to:
            continue
        if s["kind"] in ("nyukin", "shiharai"):
            for k in s["kins"]:
                kins[k["kin"]] += k["amount"]
        elif s["kind"] in ("uriage", "shiire", "material") and s["isPay"]:
            h, kb = slip(s, asis), s["kubun"]
            if kb == 99 and s["kind"] == "material":
                tax[0] += h["kin"]  # 生地付属の99は税として積む
            else:
                r["sonota" if kb == 99 else "nebiki" if kb >= 30 else "henpin" if kb >= 20 else "main"] += h["kin"]
            for i in range(3):
                taxable[i] += sign(kb) * h["taxable"][i]
                if unit:
                    tax[i] += sign(kb) * h["tax"][i]
                else:
                    raw[i] += sign(kb) * h["taxable"][i] * rate(i + 1, s["day"])
    tax = [tax[i] + round_tax(raw[i], how) for i in range(3)]
    total = r["main"] - r["henpin"] - r["nebiki"] + r["sonota"] + sum(tax)
    paid = sum(kins.values())
    return {**r, "taxable": taxable, "tax": tax, "total": total, "kins": list(kins.values()), "paid": paid, "balance": total - paid}


def last(y, m):
    return calendar.monthrange(y, m)[1]


def period(shimes, ym, shime):
    """直前の締日の翌日〜当該締日。締日を持たない取引先は None"""
    days = sorted({99 if d == 0 else d for d in (shimes if any(shimes) else (99,)) if d or not any(shimes)})
    if shime not in days:
        return None
    y, m = int(ym[:4]), int(ym[4:])
    day = lambda y, m, d: dt.date(y, m, min(d, last(y, m)))
    end, i = day(y, m, shime), days.index(shime)
    prev = day(y, m, days[i - 1]) if i else day(y - (m == 1), 12 if m == 1 else m - 1, days[-1])
    return (prev + dt.timedelta(1)).strftime("%Y%m%d"), end.strftime("%Y%m%d")


def due(code, ym):
    pm, pd = TORI[code][3:]
    n = int(ym[:4]) * 12 + int(ym[4:]) - 1 + pm
    y, m = n // 12, n % 12 + 1
    return f"{y}{m:02}{min(pd or 99, last(y, m)):02}"


def bills(slips, codes, asis):
    out = []
    for ym, sh in BILLS:
        for c in codes:
            if p := period(TORI[c][0], ym, sh):
                out.append({"ym": ym, "shime": sh, "code": c, "from": p[0], "to": p[1], "due": due(c, ym), **balance(slips, c, *p, asis)})
    return out


def kake(slips, codes, asis):
    out = []
    for ym in ("202610", "202611"):
        for c in codes:
            b = balance(slips, c, ym + "01", ym + "31", asis)
            if any(s.get("tori") == c and s["kake"][:6] == ym and ("kins" in s or s["isPay"]) and s["kind"] in ("uriage", "shiire", "material", "nyukin", "shiharai") for s in slips):
                out.append({"ym": ym, "code": c, **b})
    return out


def end_flags(slips, orders, done, by, asis):
    """関連の実績が全SKUで足りた受注・発注を完了にする。いったん完了したら戻さない"""
    for o in orders:
        kind = "uriage" if o["kind"] == "juchu" else "shiire"
        if by.get("rel") != o["id"] or by["kind"] != kind:
            continue
        got = {}
        for s in slips:
            if s["kind"] == kind and s.get("rel") == o["id"] and (asis or s["tori"] == o["tori"]):
                for l in s["lines"]:
                    got[l["sku"]] = got.get(l["sku"], 0) + l["su"] * sign(s["kubun"])
        if got and all(got.get(l["sku"], 0) >= l["su"] for l in o["lines"]):
            done.add(o["id"])


# ---------------- 組み立て ----------------
def both(fn):
    """期待値。現行コードの計算が違うときだけ asis を付ける"""
    e, a = fn(False), fn(True)
    return e, (a if a != e else None)


def build():
    live, done, doneA, snaps = {}, set(), set(), {}
    for st in steps:
        st.setdefault("kubun", 10), st.setdefault("isPay", 1), st.setdefault("kake", st["day"])
        if st["kind"] == "tenuri":
            st.setdefault("soko", st.get("tori"))
        if st["op"] != "insert":
            base = live[st["target"]]
            for k in ("tori", "soko", "ido", "isPay"):
                if k in base:
                    st[k] = base[k]
            if "rel" in base:
                st.setdefault("rel", base["rel"])
        if st["kind"] == "chosei" and st["reason"] >= "20":
            st["lines"] = [{**l, "su": -l["su"]} for l in st["lines"]]
        key = st.get("target", st["id"])
        if st["op"] == "delete":
            live.pop(key)
        else:
            live[key] = {**copy.deepcopy(st), "id": key}
            if "kins" in st:
                st["expect"] = {"kin": sum(k["amount"] for k in st["kins"])}
            else:
                st["expect"], a = both(lambda asis: slip(live[key], asis))
                if a:
                    st["asis"] = a
        slips = list(live.values())
        orders = [s for s in slips if s["kind"] in ("juchu", "hachu")]
        end_flags(slips, orders, done, st, False), end_flags(slips, orders, doneA, st, True)
        if st.get("rel", "")[:2] in ("SO", "PO"):
            st["endFlag"] = int(st["rel"] in done)
            if (st["rel"] in doneA) != (st["rel"] in done):
                st["endFlagAsis"] = int(st["rel"] in doneA)
        e, a = both(lambda asis: stock(slips, asis))
        snaps[st["phase"]] = {"stock": e, **({"stockAsis": a} if a else {})}
        if st["phase"] in ("F7", "F8"):
            for name, fn, codes in (("uriSei", bills, TOKUI), ("kaiShi", bills, SHIIRE), ("uriKake", kake, TOKUI), ("kaiKake", kake, SHIIRE)):
                rows, was = fn(slips, codes, False), {(w["ym"], w.get("shime"), w["code"]): w for w in fn(slips, codes, True)}
                for r in rows:
                    w = was.get((r["ym"], r.get("shime"), r["code"]))
                    if r != w:
                        r["asis"] = w
                snaps[st["phase"]][name] = rows
    for st in steps:  # 判断待ちの印がない伝票は、現行の計算でも同じ値になる
        assert "tag" in st or not ({"asis", "endFlagAsis"} & st.keys()), st["id"]
    for sn in snaps.values():
        for r in sum((sn.get(k, []) for k in ("uriSei", "kaiShi", "uriKake", "kaiKake")), []):
            assert "asis" not in r or r["code"] in ("T7", "T8", "V7"), r
    return snaps


# ---------------- 表 ----------------
YMD = lambda d: f"{d[2:4]}/{d[4:6]}/{d[6:]}"
NUM = lambda n: f"{n:,}"


def tables(snaps):
    o = ["<!-- CASES -->"]
    for ph, name in PHASES.items():
        o += ["", f"#### {ph} {name}", "", "| ID | 画面 | 日付（掛計上日） | 区分 | 取引先・場所 | 関連No | 内容 | 明細（SKU×数量@単価） | 金額 | 課税対象 10%／8%／0% | 税 10%／8% | 完了 |", "|---|---|---|---:|---|---|---|---|---:|---|---|---|"]
        for s in (s for s in steps if s["phase"] == ph):
            e = s.get("expect", {})
            day = YMD(s["day"]) + (f"（{YMD(s['kake'])}）" if s["kake"] != s["day"] else "")
            place = "／".join(x for x in (s.get("tori"), s.get("soko") if s.get("soko") != s.get("tori") else None) if x) + (f"→{s['ido']}" if "ido" in s else "")
            lines = "、".join((f"{l['sku'] or '商品なし'}×{l['su']}" + (f"（金額{NUM(l['kin'])}）" if l["kin"] is not None else f"@{NUM(l['tanka'])}")) for l in s["lines"])
            lines = lines or "、".join(f"金種{k['kin']} {NUM(k['amount'])}" for k in s.get("kins", [])) or "－"
            rel = s.get("rel") or (str(s["relNo"]) if "relNo" in s else "なし")
            what = s["what"] + (f"【{s['tag']}】" if "tag" in s else "") + (f"［{s['target']}を{'訂正' if s['op'] == 'update' else '削除'}］" if s["op"] != "insert" else "")
            tx, tb = e.get("tax"), e.get("taxable")
            o.append(f"| {s['id']} | {KIND[s['kind']]} | {day} | {s['kubun'] if s['kind'] not in ('nyukin', 'shiharai', 'ido', 'idoOut', 'idoIn', 'chosei') else '－'} | {place} | {rel} | {what} | {lines} "
                     f"| {NUM(e['kin']) if e else '－'} | {'／'.join(map(NUM, tb)) if tb else '－'} | {'／'.join(map(NUM, tx[:2])) if tx else '－'} | {('済' if s['endFlag'] else '未') if 'endFlag' in s else '－'} |")
    o += ["", "<!-- STOCK -->", "", "| 場所 | " + " | ".join(SKUS) + " | 計 |", "|---|" + "---:|" * (len(SKUS) + 1)]
    for ph in ("F2", "F3", "F4", "F6", "F8"):
        q, t = snaps[ph]["stock"]["qty"], snaps[ph]["stock"]["transit"]
        for p in PLACES:
            v, w = ([sum(d.get(f"{p}/{k}", {}).values()) for k in SKUS] for d in (q, t))
            if any(v) or any(w):
                o.append(f"| {ph} {p} | " + " | ".join(f"{a}" + (f"／積{b}" if b else "") for a, b in zip(v, w)) + f" | {sum(v)}" + (f"／積{sum(w)}" if any(w) else "") + " |")
    for key, title, isuri in (("uriSei", "BILL", 1), ("kaiShi", "PAY", 0), ("uriKake", "URIKAKE", 1), ("kaiKake", "KAIKAKE", 0)):
        head = ["月", "取引先"] + (["締日", "期間", "予定日"] if key in ("uriSei", "kaiShi") else []) + ["売上" if isuri else "仕入", "返品", "値引", "その他", "税10%", "税8%", "合計", "入金" if isuri else "支払", "残高"]
        o += ["", f"<!-- {title} -->", "", "| " + " | ".join(head) + " |", "|" + "".join("---|" if i < (5 if "締日" in head else 2) else "---:|" for i in range(len(head)))]
        for r in snaps["F7"][key]:
            if key in ("uriSei", "kaiShi") and not any((r["total"], r["paid"], r["main"], r["henpin"])):
                continue
            c = [r["ym"], r["code"]] + (["末日" if r["shime"] == 99 else f"{r['shime']}日", f"{YMD(r['from'])}〜{YMD(r['to'])}", YMD(r["due"])] if "shime" in r else [])
            c += [NUM(r[k]) for k in ("main", "henpin", "nebiki", "sonota")] + [NUM(r["tax"][0]), NUM(r["tax"][1]), NUM(r["total"]), NUM(r["paid"]), NUM(r["balance"])]
            o.append("| " + " | ".join(c) + " |")
    o += ["", "<!-- ASIS -->", "", "| 対象 | 期待値 | 現行コードの見込み |", "|---|---|---|"]
    show = lambda r: f"合計{NUM(r['total'])}（本体{NUM(r['main'])}／返品{NUM(r['henpin'])}／その他{NUM(r['sonota'])}／税{NUM(sum(r['tax']))}）"
    for key, title in (("uriSei", "請求"), ("kaiShi", "支払")):
        o += [f"| {title} {r['ym']} {r['code']} | {show(r)} | {show(r['asis'])} |" for r in snaps["F7"][key] if "asis" in r]
    parts = re.split(r"<!-- (\w+) -->\n", "\n".join(o) + "\n")
    return dict(zip(parts[1::2], (p.strip("\n") for p in parts[2::2])))


if __name__ == "__main__":
    snaps = build()
    data = {
        "prefix": P, "shohin": [{"key": k, "name": SHOHIN_NAME[k], "brand": v[0], "item": v[1], "tax": v[2], "jodai": v[3], "genka": v[4], "isZaiko": v[5]} for k, v in SHOHIN.items()],
        "places": [{"key": k, "tenType": v} for k, v in PLACES.items()],
        "tokui": [{"key": k, "shime": v[0], "unit": v[1], "rounding": v[2], "payMonth": v[3], "payDay": v[4]} for k, v in TOKUI.items()],
        "shiire": [{"key": k, "shime": v[0], "unit": v[1], "rounding": v[2], "payMonth": v[3], "payDay": v[4]} for k, v in SHIIRE.items()],
        "material": [{"key": k, "tax": v} for k, v in MATERIAL.items()],
        "bills": [{"ym": y, "shime": s} for y, s in BILLS], "steps": steps, "phases": [{"id": k, "name": PHASES[k], **snaps[k]} for k in PHASES],
    }
    (HERE / "cases.json").write_bytes((json.dumps(data, ensure_ascii=False, indent=1) + "\n").replace("\n", "\r\n").encode("utf-8"))
    spec = SPEC.read_text(encoding="utf-8-sig")
    for name, table in tables(snaps).items():
        spec, n = re.subn(rf"(<!-- totalflow:{name} -->\n).*?(<!-- /totalflow:{name} -->)", lambda m: f"{m[1]}\n{table}\n\n{m[2]}", spec, flags=re.S)
        assert n == 1, name
    SPEC.write_text(spec, encoding="utf-8-sig", newline="\r\n")
    print(f"steps={len(steps)} 判断待ち={sum('tag' in s for s in steps)}")
