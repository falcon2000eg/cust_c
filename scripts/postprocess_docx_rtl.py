#!/usr/bin/env python3
"""
Post-processes a Pandoc-generated DOCX into a publication-grade Arabic RTL Word document.
Uses only Python stdlib + lxml (no external pip dependencies).
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import tempfile
import zipfile
from lxml import etree

W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
R_NS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
XML_NS = "http://www.w3.org/XML/1998/namespace"
REL_NS = "http://schemas.openxmlformats.org/package/2006/relationships"
CT_NS = "http://schemas.openxmlformats.org/package/2006/content-types"

W = f"{{{W_NS}}}"
R = f"{{{R_NS}}}"
XML = f"{{{XML_NS}}}"

ARABIC_RE = re.compile(r"[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF]")
LATIN_OR_DIGIT_RE = re.compile(r"[A-Za-z0-9]")

ARABIC_FONT = "Segoe UI"
MONO_FONT = "Consolas"

# Palette (matches CustomerIssuesManager clean executive navy/slate palette)
COLOR_NAVY = "0F294A"
COLOR_NAVY_MED = "1E3A5F"
COLOR_PRIMARY = "1D4ED8"
COLOR_TEXT = "1E293B"
COLOR_MUTED = "475569"
COLOR_SUBTLE_TEXT = "64748B"
COLOR_BORDER = "CBD5E1"
COLOR_ZEBRA = "F8FAFC"
COLOR_CODE_BG = "F1F5F9"
COLOR_CODE_AR_BG = "EFF6FF"
COLOR_WHITE = "FFFFFF"


def w_el(tag: str, attrib: dict[str, str] | None = None) -> etree._Element:
    el = etree.Element(f"{W}{tag}")
    if attrib:
        for k, v in attrib.items():
            el.set(f"{W}{k}", v)
    return el


def get_or_create(parent: etree._Element, tag: str, insert_first: bool = False) -> etree._Element:
    found = parent.find(f"{W}{tag}")
    if found is not None:
        return found
    el = w_el(tag)
    if insert_first:
        parent.insert(0, el)
    else:
        parent.append(el)
    return el


def remove_child(parent: etree._Element, tag: str) -> None:
    for child in parent.findall(f"{W}{tag}"):
        parent.remove(child)


def set_fonts(rpr: etree._Element, font_name: str, cs_font: str | None = None) -> None:
    cs = cs_font or font_name
    rfonts = get_or_create(rpr, "rFonts")
    rfonts.set(f"{W}ascii", font_name)
    rfonts.set(f"{W}hAnsi", font_name)
    rfonts.set(f"{W}cs", cs)
    rfonts.set(f"{W}eastAsia", font_name)


def set_size(rpr: etree._Element, half_pts: int) -> None:
    sz = get_or_create(rpr, "sz")
    sz.set(f"{W}val", str(half_pts))
    szcs = get_or_create(rpr, "szCs")
    szcs.set(f"{W}val", str(half_pts))


def set_bold(rpr: etree._Element, enabled: bool = True) -> None:
    remove_child(rpr, "b")
    remove_child(rpr, "bCs")
    if enabled:
        rpr.append(w_el("b"))
        rpr.append(w_el("bCs"))
    else:
        rpr.append(w_el("b", {"val": "0"}))
        rpr.append(w_el("bCs", {"val": "0"}))


def set_color(rpr: etree._Element, hex_color: str) -> None:
    col = get_or_create(rpr, "color")
    col.set(f"{W}val", hex_color)


def set_shading(parent: etree._Element, fill_hex: str) -> None:
    shd = get_or_create(parent, "shd")
    shd.set(f"{W}val", "clear")
    shd.set(f"{W}color", "auto")
    shd.set(f"{W}fill", fill_hex)


def set_rtl(rpr: etree._Element, enabled: bool) -> None:
    remove_child(rpr, "rtl")
    if enabled:
        rpr.append(w_el("rtl"))
    else:
        rpr.append(w_el("rtl", {"val": "0"}))


def set_p_bidi(ppr: etree._Element, align: str = "start") -> None:
    """
    Sets native RTL paragraph direction (<w:bidi/>).
    IMPORTANT OOXML quirk in Microsoft Word:
      Inside a <w:bidi/> paragraph, w:jc="left" means logical START (visual RIGHT),
      and w:jc="right" means logical END (visual LEFT)!
      So for right-aligned Arabic paragraphs we use w:jc="left" (or "center" when centered).
    """
    if ppr.find(f"{W}bidi") is None:
        ppr.append(w_el("bidi"))
    jc_el = get_or_create(ppr, "jc")
    if align == "center":
        jc_el.set(f"{W}val", "center")
    elif align == "end":
        jc_el.set(f"{W}val", "right")
    else:
        jc_el.set(f"{W}val", "left")


def get_paragraph_text(p: etree._Element) -> str:
    return "".join(t.text or "" for t in p.findall(f".//{W}t"))


def get_p_style(p: etree._Element) -> str:
    ppr = p.find(f"{W}pPr")
    if ppr is None:
        return ""
    ps = ppr.find(f"{W}pStyle")
    if ps is None:
        return ""
    return ps.get(f"{W}val", "")


def has_arabic(text: str) -> bool:
    return bool(ARABIC_RE.search(text))


def build_header_xml(version: str) -> bytes:
    hdr = etree.Element(f"{W}hdr", nsmap={"w": W_NS})
    p = etree.SubElement(hdr, f"{W}p")
    ppr = etree.SubElement(p, f"{W}pPr")
    set_p_bidi(ppr, "start")
    ppr.append(w_el("spacing", {"before": "0", "after": "60"}))
    pbdr = etree.SubElement(ppr, f"{W}pBdr")
    pbdr.append(w_el("bottom", {"val": "single", "sz": "6", "space": "4", "color": COLOR_BORDER}))

    def add_run(txt: str, rtl: bool) -> None:
        r = etree.SubElement(p, f"{W}r")
        rpr = etree.SubElement(r, f"{W}rPr")
        set_fonts(rpr, ARABIC_FONT)
        set_size(rpr, 17)  # 8.5pt
        set_color(rpr, COLOR_SUBTLE_TEXT)
        set_rtl(rpr, rtl)
        t = etree.SubElement(r, f"{W}t")
        t.set(f"{XML}space", "preserve")
        t.text = txt

    add_run("دليل المستخدم الرسمي — نظام إدارة شكاوى العملاء — الإصدار ", True)
    add_run(f"v{version}", False)
    return etree.tostring(hdr, xml_declaration=True, encoding="UTF-8", standalone=True)


def add_field_runs(p: etree._Element, field_name: str, size_half_pts: int = 17, color: str = COLOR_SUBTLE_TEXT) -> None:
    def make_rpr() -> etree._Element:
        rpr = w_el("rPr")
        set_fonts(rpr, ARABIC_FONT)
        set_size(rpr, size_half_pts)
        set_color(rpr, color)
        set_rtl(rpr, False)
        return rpr

    r1 = etree.SubElement(p, f"{W}r")
    r1.append(make_rpr())
    r1.append(w_el("fldChar", {"fldCharType": "begin"}))

    r2 = etree.SubElement(p, f"{W}r")
    r2.append(make_rpr())
    instr = etree.SubElement(r2, f"{W}instrText")
    instr.set(f"{XML}space", "preserve")
    instr.text = f" {field_name} "

    r3 = etree.SubElement(p, f"{W}r")
    r3.append(make_rpr())
    r3.append(w_el("fldChar", {"fldCharType": "separate"}))

    r4 = etree.SubElement(p, f"{W}r")
    r4.append(make_rpr())
    t = etree.SubElement(r4, f"{W}t")
    t.text = "1"

    r5 = etree.SubElement(p, f"{W}r")
    r5.append(make_rpr())
    r5.append(w_el("fldChar", {"fldCharType": "end"}))


def build_footer_xml(version: str) -> bytes:
    ftr = etree.Element(f"{W}ftr", nsmap={"w": W_NS})
    p = etree.SubElement(ftr, f"{W}p")
    ppr = etree.SubElement(p, f"{W}pPr")
    set_p_bidi(ppr, "center")
    ppr.append(w_el("spacing", {"before": "60", "after": "0"}))
    pbdr = etree.SubElement(ppr, f"{W}pBdr")
    pbdr.append(w_el("top", {"val": "single", "sz": "6", "space": "4", "color": COLOR_BORDER}))

    def add_text_run(txt: str, rtl: bool) -> None:
        r = etree.SubElement(p, f"{W}r")
        rpr = etree.SubElement(r, f"{W}rPr")
        set_fonts(rpr, ARABIC_FONT)
        set_size(rpr, 17)  # 8.5pt
        set_color(rpr, COLOR_SUBTLE_TEXT)
        set_rtl(rpr, rtl)
        t = etree.SubElement(r, f"{W}t")
        t.set(f"{XML}space", "preserve")
        t.text = txt

    add_text_run("صفحة ", True)
    add_field_runs(p, "PAGE", 17, COLOR_NAVY_MED)
    add_text_run(" من ", True)
    add_field_runs(p, "NUMPAGES", 17, COLOR_NAVY_MED)
    add_text_run("   |   نظام إدارة شكاوى العملاء — ", True)
    add_text_run(f"CustomerIssuesManager v{version} (Apache-2.0)", False)
    return etree.tostring(ftr, xml_declaration=True, encoding="UTF-8", standalone=True)


def update_styles_xml(data: bytes, body_half_pts: int) -> bytes:
    root = etree.fromstring(data)

    doc_defaults = get_or_create(root, "docDefaults", insert_first=True)
    rpr_default = doc_defaults.find(f"{W}rPrDefault")
    if rpr_default is None:
        rpr_default = w_el("rPrDefault")
        ppr_existing = doc_defaults.find(f"{W}pPrDefault")
        if ppr_existing is not None:
            doc_defaults.insert(list(doc_defaults).index(ppr_existing), rpr_default)
        else:
            doc_defaults.insert(0, rpr_default)
    rpr = get_or_create(rpr_default, "rPr")
    set_fonts(rpr, ARABIC_FONT)
    set_size(rpr, body_half_pts)
    set_color(rpr, COLOR_TEXT)
    lang = get_or_create(rpr, "lang")
    lang.set(f"{W}val", "en-US")
    lang.set(f"{W}bidi", "ar-EG")

    ppr_default = get_or_create(doc_defaults, "pPrDefault")
    ppr = get_or_create(ppr_default, "pPr")
    set_p_bidi(ppr, "start")
    sp = get_or_create(ppr, "spacing")
    sp.set(f"{W}before", "0")
    sp.set(f"{W}after", "90")
    sp.set(f"{W}line", "270")
    sp.set(f"{W}lineRule", "auto")

    heading_specs = {
        "Title": (34, COLOR_WHITE, 0, 120),
        "Heading1": (32, COLOR_WHITE, 0, 120),
        "Heading2": (27, COLOR_NAVY_MED, 220, 90),
        "Heading3": (23, COLOR_PRIMARY, 145, 55),
        "Heading4": (21, COLOR_MUTED, 110, 40),
    }

    for style in root.findall(f"{W}style"):
        sid = style.get(f"{W}styleId", "")
        stype = style.get(f"{W}type", "")

        if stype == "paragraph":
            sppr = get_or_create(style, "pPr")
            set_p_bidi(sppr, "start")
            srpr = get_or_create(style, "rPr")
            set_fonts(srpr, ARABIC_FONT)

            if sid in heading_specs:
                h_size, h_color, h_before, h_after = heading_specs[sid]
                set_size(srpr, h_size)
                set_bold(srpr, True)
                set_color(srpr, h_color)
                remove_child(srpr, "rtl")
                if sppr.find(f"{W}keepNext") is None:
                    sppr.append(w_el("keepNext"))
                if sppr.find(f"{W}keepLines") is None:
                    sppr.append(w_el("keepLines"))
                ssp = get_or_create(sppr, "spacing")
                ssp.set(f"{W}before", str(h_before))
                ssp.set(f"{W}after", str(h_after))
                ssp.set(f"{W}line", "245")
                ssp.set(f"{W}lineRule", "auto")

                if sid == "Heading2":
                    pbdr = get_or_create(sppr, "pBdr")
                    remove_child(pbdr, "bottom")
                    pbdr.append(w_el("bottom", {"val": "single", "sz": "8", "space": "4", "color": COLOR_BORDER}))

            elif sid in ("Normal", "BodyText", "FirstParagraph", "Compact"):
                set_size(srpr, body_half_pts)
                set_color(srpr, COLOR_TEXT)
                ssp = get_or_create(sppr, "spacing")
                ssp.set(f"{W}before", "0")
                ssp.set(f"{W}after", "85" if sid != "Compact" else "48")
                ssp.set(f"{W}line", "268")
                ssp.set(f"{W}lineRule", "auto")

        elif stype == "character":
            srpr = get_or_create(style, "rPr")
            if sid == "VerbatimChar":
                set_fonts(srpr, MONO_FONT, ARABIC_FONT)
                set_size(srpr, max(17, body_half_pts - 2))
                set_color(srpr, COLOR_NAVY)
            elif sid == "Hyperlink":
                set_color(srpr, COLOR_PRIMARY)

    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def update_numbering_xml(data: bytes) -> bytes:
    root = etree.fromstring(data)
    for lvl in root.findall(f".//{W}lvl"):
        ppr = get_or_create(lvl, "pPr")
        set_p_bidi(ppr, "start")
        ind = ppr.find(f"{W}ind")
        if ind is not None:
            left = ind.get(f"{W}left")
            if left is not None:
                try:
                    val = int(left)
                    if val > 420:
                        ind.set(f"{W}left", str(int(val * 0.78)))
                except ValueError:
                    pass
        rpr = get_or_create(lvl, "rPr")
        set_fonts(rpr, ARABIC_FONT)
        set_color(rpr, COLOR_NAVY_MED)
    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def style_runs_in_paragraph(
    p: etree._Element,
    body_half_pts: int,
    force_color: str | None = None,
    force_size: int | None = None,
    force_bold: bool | None = None,
    allow_code_shading: bool = True,
) -> None:
    for r in p.findall(f".//{W}r"):
        rpr = get_or_create(r, "rPr", insert_first=True)
        rstyle = rpr.find(f"{W}rStyle")
        rstyle_val = rstyle.get(f"{W}val", "") if rstyle is not None else ""
        text = "".join(t.text or "" for t in r.findall(f"{W}t"))
        text_has_arabic = has_arabic(text)
        text_has_latin_or_digit = bool(LATIN_OR_DIGIT_RE.search(text))

        if rstyle_val == "VerbatimChar":
            if text_has_arabic:
                set_fonts(rpr, ARABIC_FONT)
                set_size(rpr, force_size or max(17, body_half_pts - 1))
                set_color(rpr, force_color or COLOR_NAVY_MED)
                if allow_code_shading:
                    set_shading(rpr, COLOR_CODE_AR_BG)
                else:
                    remove_child(rpr, "shd")
                set_rtl(rpr, True)
            else:
                set_fonts(rpr, MONO_FONT, ARABIC_FONT)
                set_size(rpr, force_size or max(17, body_half_pts - 2))
                set_color(rpr, force_color or COLOR_NAVY)
                if allow_code_shading:
                    set_shading(rpr, COLOR_CODE_BG)
                else:
                    remove_child(rpr, "shd")
                set_rtl(rpr, False if text_has_latin_or_digit else True)
        else:
            set_fonts(rpr, ARABIC_FONT)
            if force_size is not None:
                set_size(rpr, force_size)
            if force_color is not None:
                set_color(rpr, force_color)
            if force_bold is not None:
                set_bold(rpr, force_bold)
            if text.strip():
                # Keep punctuation-only runs in RTL context so parentheses never double/invert
                if text_has_arabic or not text_has_latin_or_digit:
                    set_rtl(rpr, True)
                else:
                    set_rtl(rpr, False)


def style_callout_paragraph(p: etree._Element, body_half_pts: int) -> None:
    txt = get_paragraph_text(p).strip()
    if txt.startswith("تنبيه"):
        fill, border_col, text_col = "FFFBEB", "D97706", "78350F"
    elif txt.startswith("نصيحة"):
        fill, border_col, text_col = "ECFDF5", "059669", "065F46"
    else:
        fill, border_col, text_col = "EFF6FF", COLOR_PRIMARY, COLOR_NAVY

    ppr = get_or_create(p, "pPr", insert_first=True)
    set_p_bidi(ppr, "start")
    set_shading(ppr, fill)

    pbdr = get_or_create(ppr, "pBdr")
    for side in ("top", "left", "bottom", "right"):
        remove_child(pbdr, side)
    pbdr.append(w_el("right", {"val": "single", "sz": "24", "space": "8", "color": border_col}))
    pbdr.append(w_el("top", {"val": "single", "sz": "4", "space": "5", "color": border_col}))
    pbdr.append(w_el("bottom", {"val": "single", "sz": "4", "space": "5", "color": border_col}))
    pbdr.append(w_el("left", {"val": "single", "sz": "4", "space": "6", "color": border_col}))

    ind = get_or_create(ppr, "ind")
    ind.set(f"{W}left", "120")
    ind.set(f"{W}right", "140")

    sp = get_or_create(ppr, "spacing")
    sp.set(f"{W}before", "95")
    sp.set(f"{W}after", "115")
    sp.set(f"{W}line", "260")
    sp.set(f"{W}lineRule", "auto")

    if ppr.find(f"{W}keepLines") is None:
        ppr.append(w_el("keepLines"))

    style_runs_in_paragraph(
        p,
        body_half_pts,
        force_color=text_col,
        force_size=max(18, body_half_pts - 1),
        allow_code_shading=False,
    )


def style_table(tbl: etree._Element, body_half_pts: int) -> None:
    tbl_pr = get_or_create(tbl, "tblPr", insert_first=True)
    if tbl_pr.find(f"{W}bidiVisual") is None:
        tbl_pr.append(w_el("bidiVisual"))

    remove_child(tbl_pr, "tblW")
    tbl_pr.append(w_el("tblW", {"w": "5000", "type": "pct"}))

    remove_child(tbl_pr, "tblLayout")
    tbl_pr.append(w_el("tblLayout", {"type": "autofit"}))

    remove_child(tbl_pr, "tblBorders")
    borders = w_el("tblBorders")
    for side in ("top", "left", "bottom", "right", "insideH", "insideV"):
        borders.append(w_el(side, {"val": "single", "sz": "4", "space": "0", "color": COLOR_BORDER}))
    tbl_pr.append(borders)

    remove_child(tbl_pr, "tblCellMar")
    cell_mar = w_el("tblCellMar")
    cell_mar.append(w_el("top", {"w": "68", "type": "dxa"}))
    cell_mar.append(w_el("bottom", {"w": "68", "type": "dxa"}))
    cell_mar.append(w_el("left", {"w": "105", "type": "dxa"}))
    cell_mar.append(w_el("right", {"w": "105", "type": "dxa"}))
    tbl_pr.append(cell_mar)

    rows = tbl.findall(f"{W}tr")
    num_cols = len(rows[0].findall(f"{W}tc")) if rows else 0
    table_font_sz = 17 if num_cols >= 4 else max(18, body_half_pts - 2)

    centered_col_indices: set[int] = set()
    shortcut_col_indices: set[int] = set()
    if rows:
        header_cells = rows[0].findall(f"{W}tc")
        for idx, hc in enumerate(header_cells):
            htxt = "".join(t.text or "" for t in hc.findall(f".//{W}t")).strip()
            if any(k in htxt for k in ("إلزامي", "موظف", "مدير النظام")):
                centered_col_indices.add(idx)
            if "الاختصار" in htxt:
                shortcut_col_indices.add(idx)

    for r_idx, tr in enumerate(rows):
        tr_pr = get_or_create(tr, "trPr", insert_first=True)
        if tr_pr.find(f"{W}cantSplit") is None:
            tr_pr.append(w_el("cantSplit"))
        is_header = r_idx == 0
        if is_header and tr_pr.find(f"{W}tblHeader") is None:
            tr_pr.append(w_el("tblHeader"))

        cells = tr.findall(f"{W}tc")
        for c_idx, tc in enumerate(cells):
            tc_pr = get_or_create(tc, "tcPr", insert_first=True)
            if c_idx in shortcut_col_indices:
                remove_child(tc_pr, "tcW")
                tc_pr.append(w_el("tcW", {"w": "1200", "type": "pct"}))  # 24% width so Ctrl+Shift+D fits on one line
            v_align = get_or_create(tc_pr, "vAlign")
            v_align.set(f"{W}val", "center")

            if is_header:
                set_shading(tc_pr, COLOR_NAVY_MED)
            elif r_idx % 2 == 0:
                set_shading(tc_pr, COLOR_ZEBRA)
            else:
                set_shading(tc_pr, COLOR_WHITE)

            for p in tc.findall(f"{W}p"):
                ppr = get_or_create(p, "pPr", insert_first=True)
                align = "center" if (c_idx in centered_col_indices or c_idx in shortcut_col_indices) else "start"
                set_p_bidi(ppr, align)
                sp = get_or_create(ppr, "spacing")
                sp.set(f"{W}before", "0")
                sp.set(f"{W}after", "25")
                sp.set(f"{W}line", "245")
                sp.set(f"{W}lineRule", "auto")

                if is_header:
                    if ppr.find(f"{W}keepNext") is None:
                        ppr.append(w_el("keepNext"))
                    style_runs_in_paragraph(
                        p,
                        body_half_pts,
                        force_color=COLOR_WHITE,
                        force_size=table_font_sz,
                        force_bold=True,
                        allow_code_shading=False,
                    )
                else:
                    cell_txt = get_paragraph_text(p).strip()
                    color_override = None
                    bold_override = None
                    if cell_txt == "مسموح":
                        color_override = "15803D"
                        bold_override = True
                    elif cell_txt == "غير مسموح":
                        color_override = "B91C1C"
                        bold_override = True
                    cell_font_sz = 17 if c_idx in shortcut_col_indices else table_font_sz
                    style_runs_in_paragraph(
                        p,
                        body_half_pts,
                        force_color=color_override,
                        force_size=cell_font_sz,
                        force_bold=bold_override,
                    )


def update_document_xml(data: bytes, body_half_pts: int, header_rid: str, footer_rid: str) -> bytes:
    root = etree.fromstring(data)
    body = root.find(f"{W}body")
    if body is None:
        return data

    to_remove = []
    first_h1_styled = False
    styled_subtitle = False

    for child in list(body):
        if child.tag == f"{W}p":
            pstyle = get_p_style(child)
            txt = get_paragraph_text(child).strip()

            ppr = child.find(f"{W}pPr")
            has_hr_border = ppr is not None and ppr.find(f"{W}pBdr/{W}bottom") is not None and not txt
            if pstyle == "HorizontalRule" or has_hr_border:
                to_remove.append(child)
                continue

            if pstyle == "Heading1" and not first_h1_styled:
                first_h1_styled = True
                ppr = get_or_create(child, "pPr", insert_first=True)
                set_p_bidi(ppr, "start")
                set_shading(ppr, COLOR_NAVY)
                pbdr = get_or_create(ppr, "pBdr")
                for side in ("top", "left", "bottom", "right"):
                    remove_child(pbdr, side)
                    pbdr.append(w_el(side, {"val": "single", "sz": "14", "space": "10", "color": COLOR_NAVY}))
                pbdr.find(f"{W}bottom").set(f"{W}color", COLOR_PRIMARY)
                pbdr.find(f"{W}bottom").set(f"{W}sz", "18")
                sp = get_or_create(ppr, "spacing")
                sp.set(f"{W}before", "0")
                sp.set(f"{W}after", "95")
                style_runs_in_paragraph(
                    child,
                    body_half_pts,
                    force_color=COLOR_WHITE,
                    force_size=32,
                    force_bold=True,
                    allow_code_shading=False,
                )
                continue

            if first_h1_styled and not styled_subtitle and txt.startswith("الإصدار:"):
                styled_subtitle = True
                ppr = get_or_create(child, "pPr", insert_first=True)
                set_p_bidi(ppr, "start")
                set_shading(ppr, COLOR_ZEBRA)
                pbdr = get_or_create(ppr, "pBdr")
                for side in ("top", "left", "bottom", "right"):
                    remove_child(pbdr, side)
                pbdr.append(w_el("right", {"val": "single", "sz": "18", "space": "8", "color": COLOR_PRIMARY}))
                pbdr.append(w_el("top", {"val": "single", "sz": "4", "space": "5", "color": COLOR_BORDER}))
                pbdr.append(w_el("bottom", {"val": "single", "sz": "4", "space": "5", "color": COLOR_BORDER}))
                pbdr.append(w_el("left", {"val": "single", "sz": "4", "space": "6", "color": COLOR_BORDER}))
                sp = get_or_create(ppr, "spacing")
                sp.set(f"{W}before", "0")
                sp.set(f"{W}after", "130")
                style_runs_in_paragraph(
                    child,
                    body_half_pts,
                    force_color=COLOR_NAVY_MED,
                    force_size=max(18, body_half_pts - 2),
                    allow_code_shading=False,
                )
                continue

            if pstyle == "BlockText":
                style_callout_paragraph(child, body_half_pts)
                continue

            ppr = get_or_create(child, "pPr", insert_first=True)
            set_p_bidi(ppr, "start")

            if pstyle == "Heading2":
                style_runs_in_paragraph(child, body_half_pts, force_color=COLOR_NAVY_MED, force_size=27, force_bold=True, allow_code_shading=False)
            elif pstyle == "Heading3":
                style_runs_in_paragraph(child, body_half_pts, force_color=COLOR_PRIMARY, force_size=23, force_bold=True, allow_code_shading=False)
            elif pstyle == "Heading4":
                style_runs_in_paragraph(child, body_half_pts, force_color=COLOR_MUTED, force_size=21, force_bold=True, allow_code_shading=False)
            else:
                style_runs_in_paragraph(child, body_half_pts)

        elif child.tag == f"{W}tbl":
            style_table(child, body_half_pts)

    for el in to_remove:
        body.remove(el)

    sect_pr = body.find(f"{W}sectPr")
    if sect_pr is None:
        sect_pr = etree.SubElement(body, f"{W}sectPr")

    for tag in ("headerReference", "footerReference", "pgSz", "pgMar", "bidi", "titlePg"):
        remove_child(sect_pr, tag)

    hdr_ref = w_el("headerReference", {"type": "default"})
    hdr_ref.set(f"{R}id", header_rid)
    sect_pr.insert(0, hdr_ref)

    ftr_ref = w_el("footerReference", {"type": "default"})
    ftr_ref.set(f"{R}id", footer_rid)
    sect_pr.insert(1, ftr_ref)

    ftr_first = w_el("footerReference", {"type": "first"})
    ftr_first.set(f"{R}id", footer_rid)
    sect_pr.insert(2, ftr_first)

    sect_pr.append(w_el("pgSz", {"w": "11906", "h": "16838"}))
    sect_pr.append(w_el("pgMar", {
        "top": "1020",     # 1.8 cm
        "right": "964",    # 1.7 cm
        "bottom": "1020",  # 1.8 cm
        "left": "964",     # 1.7 cm
        "header": "510",   # 0.9 cm
        "footer": "510",   # 0.9 cm
        "gutter": "0",
    }))
    sect_pr.append(w_el("titlePg"))
    sect_pr.append(w_el("bidi"))

    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def register_header_footer(
    rels_bytes: bytes, ct_bytes: bytes
) -> tuple[bytes, bytes, str, str]:
    rels_root = etree.fromstring(rels_bytes)
    existing_ids = {el.get("Id", "") for el in rels_root}

    def next_rid() -> str:
        n = 1
        while f"rId{n}" in existing_ids:
            n += 1
        rid = f"rId{n}"
        existing_ids.add(rid)
        return rid

    hdr_type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/header"
    ftr_type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer"

    existing_hdr = None
    existing_ftr = None
    for el in list(rels_root):
        target = el.get("Target", "")
        rel_type = el.get("Type", "")
        if target == "header_guide.xml" and rel_type == hdr_type:
            if existing_hdr is None:
                existing_hdr = el.get("Id", "")
            else:
                rels_root.remove(el)
        elif target == "footer_guide.xml" and rel_type == ftr_type:
            if existing_ftr is None:
                existing_ftr = el.get("Id", "")
            else:
                rels_root.remove(el)

    hdr_rid = existing_hdr or next_rid()
    if existing_hdr is None:
        etree.SubElement(
            rels_root,
            f"{{{REL_NS}}}Relationship",
            Id=hdr_rid,
            Type=hdr_type,
            Target="header_guide.xml",
        )

    ftr_rid = existing_ftr or next_rid()
    if existing_ftr is None:
        etree.SubElement(
            rels_root,
            f"{{{REL_NS}}}Relationship",
            Id=ftr_rid,
            Type=ftr_type,
            Target="footer_guide.xml",
        )

    ct_root = etree.fromstring(ct_bytes)
    existing_parts = {el.get("PartName", "") for el in ct_root}
    if "/word/header_guide.xml" not in existing_parts:
        etree.SubElement(
            ct_root,
            f"{{{CT_NS}}}Override",
            PartName="/word/header_guide.xml",
            ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml",
        )
    if "/word/footer_guide.xml" not in existing_parts:
        etree.SubElement(
            ct_root,
            f"{{{CT_NS}}}Override",
            PartName="/word/footer_guide.xml",
            ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml",
        )

    return (
        etree.tostring(rels_root, xml_declaration=True, encoding="UTF-8", standalone=True),
        etree.tostring(ct_root, xml_declaration=True, encoding="UTF-8", standalone=True),
        hdr_rid,
        ftr_rid,
    )


OOXML_CHILD_ORDERS: dict[str, dict[str, int]] = {
    f"{W}pPr": {f"{W}{name}": idx for idx, name in enumerate([
        "pStyle", "keepNext", "keepLines", "pageBreakBefore", "framePr", "widowControl",
        "numPr", "suppressLineNumbers", "pBdr", "shd", "tabs", "suppressAutoHyphens",
        "kinsoku", "wordWrap", "overflowPunct", "topLinePunct", "autoSpaceDE", "autoSpaceDN",
        "bidi", "adjustRightInd", "snapToGrid", "spacing", "ind", "contextualSpacing",
        "mirrorIndents", "suppressOverlap", "jc", "textDirection", "textAlignment",
        "textboxTightWrap", "outlineLvl", "divId", "cnfStyle", "rPr", "sectPr", "pPrChange",
    ])},
    f"{W}rPr": {f"{W}{name}": idx for idx, name in enumerate([
        "rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike",
        "outline", "shadow", "emboss", "imprint", "noProof", "snapToGrid", "vanish",
        "webHidden", "color", "spacing", "w", "kern", "position", "sz", "szCs", "highlight",
        "u", "effect", "bdr", "shd", "fitText", "vertAlign", "rtl", "cs", "em", "lang",
        "eastAsianLayout", "specVanish", "oMath", "rPrChange",
    ])},
    f"{W}tblPr": {f"{W}{name}": idx for idx, name in enumerate([
        "tblStyle", "tblpPr", "tblOverlap", "bidiVisual", "tblStyleRowBandSize",
        "tblStyleColBandSize", "tblW", "jc", "tblCellSpacing", "tblInd", "tblBorders",
        "shd", "tblLayout", "tblCellMar", "tblLook", "tblCaption", "tblDescription",
        "tblPrChange",
    ])},
    f"{W}trPr": {f"{W}{name}": idx for idx, name in enumerate([
        "cnfStyle", "divId", "gridBefore", "gridAfter", "wBefore", "wAfter", "cantSplit",
        "trHeight", "tblHeader", "tblCellSpacing", "jc", "hidden", "ins", "del", "trPrChange",
    ])},
    f"{W}tcPr": {f"{W}{name}": idx for idx, name in enumerate([
        "cnfStyle", "tcW", "gridSpan", "hMerge", "vMerge", "tcBorders", "shd", "noWrap",
        "tcMar", "textDirection", "tcFitText", "vAlign", "hideMark", "headers", "cellIns",
        "cellDel", "cellMerge", "tcPrChange",
    ])},
    f"{W}pBdr": {f"{W}{name}": idx for idx, name in enumerate([
        "top", "left", "bottom", "right", "between", "bar",
    ])},
    f"{W}tblBorders": {f"{W}{name}": idx for idx, name in enumerate([
        "top", "left", "bottom", "right", "insideH", "insideV",
    ])},
    f"{W}tcBorders": {f"{W}{name}": idx for idx, name in enumerate([
        "top", "left", "bottom", "right", "insideH", "insideV", "tl2br", "tr2bl",
    ])},
    f"{W}tblCellMar": {f"{W}{name}": idx for idx, name in enumerate([
        "top", "left", "bottom", "right",
    ])},
    f"{W}tcMar": {f"{W}{name}": idx for idx, name in enumerate([
        "top", "left", "bottom", "right",
    ])},
    f"{W}sectPr": {f"{W}{name}": idx for idx, name in enumerate([
        "headerReference", "footerReference", "footnotePr", "endnotePr", "type", "pgSz",
        "pgMar", "paperSrc", "pgBorders", "lnNumType", "pgNumType", "cols", "formProt",
        "vAlign", "noEndnote", "titlePg", "textDirection", "bidi", "rtlGutter", "docGrid",
        "printerSettings", "sectPrChange",
    ])},
}


def normalize_ooxml_order(xml_bytes: bytes) -> bytes:
    """Sort children of OOXML property containers into strict ECMA-376 schema sequence."""
    root = etree.fromstring(xml_bytes)
    for elem in root.iter():
        order_map = OOXML_CHILD_ORDERS.get(elem.tag)
        if not order_map or len(elem) <= 1:
            continue
        children = list(elem)
        sorted_children = sorted(
            enumerate(children),
            key=lambda pair: (order_map.get(pair[1].tag, 10_000), pair[0]),
        )
        if [c for _, c in sorted_children] != children:
            for child in children:
                elem.remove(child)
            for _, child in sorted_children:
                elem.append(child)
    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)


def postprocess_docx(docx_path: str, body_pt: float = 10.5, version: str = "2.0.0") -> None:
    normalized_version = version.strip().lstrip("vV") or "2.0.0"
    body_half_pts = int(round(body_pt * 2))
    fd, tmp_path = tempfile.mkstemp(suffix=".docx", dir=os.path.dirname(os.path.abspath(docx_path)))
    os.close(fd)

    try:
        with zipfile.ZipFile(docx_path, "r") as zin:
            files = {info.filename: zin.read(info.filename) for info in zin.infolist()}

        # Sanity check: ensure no unparsed Markdown '**' survived Pandoc conversion
        raw_doc_text = "".join(
            t.text or "" for t in etree.fromstring(files["word/document.xml"]).findall(f".//{W}t")
        )
        if "**" in raw_doc_text:
            raise ValueError("Unparsed Markdown '**' tokens detected in generated DOCX text. Fix Markdown bold spacing.")

        rels_bytes, ct_bytes, hdr_rid, ftr_rid = register_header_footer(
            files["word/_rels/document.xml.rels"],
            files["[Content_Types].xml"],
        )
        files["word/_rels/document.xml.rels"] = rels_bytes
        files["[Content_Types].xml"] = ct_bytes
        files["word/header_guide.xml"] = normalize_ooxml_order(build_header_xml(normalized_version))
        files["word/footer_guide.xml"] = normalize_ooxml_order(build_footer_xml(normalized_version))

        if "word/styles.xml" in files:
            files["word/styles.xml"] = normalize_ooxml_order(update_styles_xml(files["word/styles.xml"], body_half_pts))
        if "word/numbering.xml" in files:
            files["word/numbering.xml"] = normalize_ooxml_order(update_numbering_xml(files["word/numbering.xml"]))
        files["word/document.xml"] = normalize_ooxml_order(
            update_document_xml(files["word/document.xml"], body_half_pts, hdr_rid, ftr_rid)
        )

        with zipfile.ZipFile(tmp_path, "w", compression=zipfile.ZIP_DEFLATED) as zout:
            for name, content in files.items():
                zout.writestr(name, content)

        os.replace(tmp_path, docx_path)
    finally:
        if os.path.exists(tmp_path):
            try:
                os.remove(tmp_path)
            except OSError:
                pass


def main() -> None:
    parser = argparse.ArgumentParser(description="Apply Arabic RTL typography and styling to a DOCX file.")
    parser.add_argument("docx_path", help="Path to the DOCX file to process in-place.")
    parser.add_argument("--body-pt", type=float, default=10.5, help="Body font size in pt (default: 10.5).")
    parser.add_argument("--version", default="2.0.0", help="Document version label without leading 'v' (default: 2.0.0).")
    args = parser.parse_args()
    postprocess_docx(args.docx_path, body_pt=args.body_pt, version=args.version)


if __name__ == "__main__":
    main()
