// دليل طبقات الرسم والانتقال إلى ArcGIS — GCSAR GeoTrace (مستند عربي RTL)
const fs = require("fs");
const {
  Document, Packer, Paragraph, TextRun, Table, TableRow, TableCell, WidthType, ShadingType,
  AlignmentType, HeadingLevel, BorderStyle, LevelFormat, Footer, PageNumber, VerticalAlign,
} = require("docx");

const FONT = "Arial";
const LRM = "‎"; // يحمي الأسماء اللاتينية من إعادة الترتيب داخل السطر العربي
const GREEN = "1E5A32", LIGHT = "E8F1EA", GRAY = "F3F3F3";

// نص مختلط: الأجزاء بين `…` تُكتب لاتينية بخط ثابت
function runs(text, opts = {}) {
  const parts = text.split("`");
  return parts.map((p, i) => i % 2 === 1
    ? new TextRun({ text: (/^\d/.test(p) ? LRM + p + LRM : p), font: "Consolas", size: opts.codeSize || (opts.size ? opts.size - 1 : 21), bold: opts.bold, color: opts.codeColor || "1F3B70" })
    : new TextRun({ text: p, font: FONT, rightToLeft: true, size: opts.size || 22, sizeComplexScript: opts.size || 22,
        bold: opts.bold, boldComplexScript: opts.bold, color: opts.color }));
}
const P = (text, o = {}) => new Paragraph({ bidirectional: true, spacing: { after: o.after ?? 120, line: 300 },
  alignment: o.align, children: runs(text, o), numbering: o.numbering });
const H1 = (t) => new Paragraph({ bidirectional: true, heading: HeadingLevel.HEADING_1, spacing: { before: 280, after: 140 },
  border: { bottom: { style: BorderStyle.SINGLE, size: 8, color: GREEN, space: 4 } },
  children: [new TextRun({ text: t, font: FONT, rightToLeft: true, bold: true, boldComplexScript: true, size: 30, sizeComplexScript: 30, color: GREEN })] });
const H2 = (t) => (inst++, new Paragraph({ bidirectional: true, heading: HeadingLevel.HEADING_2, spacing: { before: 200, after: 100 },
  children: [new TextRun({ text: t, font: FONT, rightToLeft: true, bold: true, boldComplexScript: true, size: 25, sizeComplexScript: 25, color: GREEN })] }));
const bullet = (t, level = 0) => P(t, { numbering: { reference: "bul", level }, after: 60 });
let inst = 0; // كل قسم فرعي يبدأ ترقيمه من 1
const step = (t) => P(t, { numbering: { reference: "num", level: 0, instance: inst }, after: 60 });
const note = (t) => new Paragraph({ bidirectional: true, spacing: { before: 80, after: 160, line: 290 },
  shading: { type: ShadingType.CLEAR, fill: "FFF6E0", color: "auto" },
  border: { right: { style: BorderStyle.SINGLE, size: 18, color: "E0A800", space: 6 } },
  children: runs(t, { size: 21 }) });

// ---------- جدول بخلايا عربية، العمود الأول لاتيني
const border = { style: BorderStyle.SINGLE, size: 4, color: "BBBBBB" };
const borders = { top: border, bottom: border, left: border, right: border };
function cell(text, width, { header = false, latin = false, fill } = {}) {
  const para = latin
    ? new Paragraph({ alignment: AlignmentType.LEFT, children: [new TextRun({ text, font: "Consolas", size: 17, bold: true, color: header ? "FFFFFF" : "1F3B70" })] })
    : new Paragraph({ bidirectional: true, children: runs(text, { size: 18, codeSize: 16, bold: header, color: header ? "FFFFFF" : undefined, codeColor: header ? "FFFFFF" : undefined }) });
  return new TableCell({ width: { size: width, type: WidthType.DXA }, borders, verticalAlign: VerticalAlign.CENTER,
    shading: { type: ShadingType.CLEAR, color: "auto", fill: header ? GREEN : (fill || "FFFFFF") },
    margins: { top: 60, bottom: 60, left: 90, right: 90 }, children: [para] });
}
function table(widths, header, rows, latinCol = -1) {
  const total = widths.reduce((a, b) => a + b, 0);
  return new Table({
    width: { size: total, type: WidthType.DXA }, columnWidths: widths, visuallyRightToLeft: true,
    rows: [
      new TableRow({ tableHeader: true, children: header.map((h, i) => cell(h, widths[i], { header: true })) }),
      ...rows.map((r, ri) => new TableRow({ cantSplit: true, children: r.map((c, i) =>
        cell(c, widths[i], { latin: i === latinCol, fill: ri % 2 ? GRAY : "FFFFFF" })) })),
    ],
  });
}

// ---------- المحتوى
const layers = [
  ["10-FIELD-BOUNDARY", "حدود الحقل", "أحمر، متصل، 0.50", "PLINE مغلقة", "مساحة الحقل"],
  ["11-PLOT-AREA", "حدود القطعة / المساحة المزروعة", "أخضر، متقطع، 0.25", "PLINE مغلقة", "المساحة المزروعة الصافية"],
  ["30-ROAD-MAIN", "طريق رئيسي", "برتقالي، متصل، 0.50", "PLINE مفتوحة (محور الطريق)", "الطول"],
  ["31-ROAD-FARM", "طريق زراعي / فرعي", "برتقالي فاتح، متقطع، 0.30", "PLINE مفتوحة", "الطول"],
  ["32-PATHS", "ممرات المشاة والخدمة", "رمادي، منقّط، 0.18", "PLINE مفتوحة", "الطول"],
  ["40-IRR-SOURCE", "مصدر المياه: بئر، مضخة، خزان", "أزرق، متصل، 0.50", "CIRCLE للبئر، PLINE مغلقة للخزان", "الموقع، ومساحة الخزان"],
  ["41-IRR-MAIN", "خط الري الرئيسي", "أزرق، متصل، 0.60 (الأعرض)", "PLINE مفتوحة", "الطول لحساب كمية الأنابيب"],
  ["42-IRR-SUBMAIN", "خط ري ثانوي", "أزرق سماوي، متصل، 0.40", "PLINE مفتوحة", "الطول"],
  ["43-IRR-MANIFOLD", "موزّع / مشعب يغذي المنقطات", "سماوي، متصل، 0.30", "PLINE مفتوحة", "الطول"],
  ["44-IRR-DRIP", "خطوط المنقطات (Laterals)", "سماوي مخضر، متقطع، 0.13 (الأرفع)", "PLINE لخط واحد ثم ARRAY", "عدد الخطوط وأطوالها لحساب أنابيب التنقيط"],
  ["45-IRR-SPRINKLER-LN", "خطوط الرشاشات", "أزرق، شرطة-نقطة، 0.25", "PLINE مفتوحة", "الطول"],
  ["46-IRR-SPRINKLERS", "مواقع الرشاشات ودوائر الرش", "بنفسجي، متصل، 0.25", "CIRCLE بنصف قطر الرش الفعلي", "التحقق من التداخل (عادة 50–60% من القطر)"],
  ["47-IRR-VALVES", "المحابس والصمامات والعدادات", "أحمر، متصل، 0.35", "CIRCLE صغيرة أو POINT", "الموقع والعدد"],
  ["48-IRR-CANAL", "قناة ري مكشوفة / سواقٍ", "سماوي، متصل، 0.50", "PLINE للمحور، أو خطان بـ OFFSET", "الطول"],
  ["49-DRAINAGE", "مصارف وخطوط صرف", "بني محمر، خط مركزي، 0.30", "PLINE مفتوحة", "الطول"],
  ["50-TREES", "الأشجار", "أخضر، متصل، 0.25", "CIRCLE بقطر التاج ثم ARRAY", "عدد الأشجار"],
  ["51-WINDBREAK", "مصدات الرياح والسياج النباتي", "أخضر، متصل، 0.35", "PLINE مفتوحة", "الطول"],
  ["60-BUILDINGS", "مبانٍ ومنشآت", "رمادي، متصل، 0.35", "PLINE مغلقة", "المساحة"],
  ["61-FENCE", "الأسوار", "رمادي غامق، شرطة-نقطة، 0.25", "PLINE مفتوحة", "الطول لحساب كمية السياج"],
  ["70-TEXT", "نصوص وملاحظات", "أصفر", "TEXT أو MTEXT", "—"],
  ["71-DIMENSIONS", "الأبعاد والأطوال", "أخضر", "DIMLINEAR و DIMALIGNED", "—"],
];
// الأوامر اللاتينية داخل الخلايا العربية تُلفّ بـ ` كي تُعرض صحيحة
const tick = (s) => s.replace(/\b(PLINE|CIRCLE|POINT|ARRAY|OFFSET|TEXT|MTEXT|DIMLINEAR|DIMALIGNED|Laterals)\b/g, "`$1`");

const auto = [
  ["00-GE-IMAGE", "الصورة المقيّسة (مقفلة)"],
  ["20-PLOTS / 21-PLOT-LABELS / 22-BLOCKS", "مخطط التجربة: القطع وأرقامها والقطاعات"],
  ["90-ANNOTATION / 91-GRID / 92-CONTROL-PTS", "شريط المقياس وسهم الشمال، شبكة الإحداثيات، نقاط التحكم"],
];

const W = 9638; // عرض النص في A4 بهوامش 2.5 سم تقريبًا
const children = [
  new Paragraph({ alignment: AlignmentType.CENTER, spacing: { after: 60 },
    children: [new TextRun({ text: "GCSAR GeoTrace", font: FONT, bold: true, size: 40, color: GREEN })] }),
  new Paragraph({ bidirectional: true, alignment: AlignmentType.CENTER, spacing: { after: 60 },
    children: [new TextRun({ text: "دليل طبقات الرسم والانتقال من AutoCAD إلى ArcGIS", font: FONT, rightToLeft: true, bold: true, boldComplexScript: true, size: 30, sizeComplexScript: 30 })] }),
  new Paragraph({ bidirectional: true, alignment: AlignmentType.CENTER, spacing: { after: 240 },
    border: { bottom: { style: BorderStyle.SINGLE, size: 6, color: GREEN, space: 8 } },
    children: [new TextRun({ text: "إعداد وتطوير: د. أيمن حجازي — الهيئة العامة للبحوث العلمية الزراعية — ٢٠٢٦", font: FONT, rightToLeft: true, size: 20, sizeComplexScript: 20, color: "555555" })] }),

  H1("١. القاعدة العامة: ارسم بالـ Polyline لا بالـ Line"),
  bullet("**Line** (`LINE`): كل ضلع كائن مستقل. خط من 10 أضلاع يصبح 10 كائنات، لا يعطي طولًا كليًا ولا مساحة، ويصبح في ArcGIS عشرة معالم منفصلة.".replace(/\*\*/g, "")),
  bullet("Polyline (`PLINE`): كائن واحد متصل. تظهر في نافذة Properties (`Ctrl+1`) قيمة `Length`، وإن كان مغلقًا تظهر `Area` أيضًا، ويصبح في ArcGIS معلمًا واحدًا."),
  bullet("استخدم `LINE` للخطوط المساعدة المؤقتة فقط. ولإغلاق Polyline اكتب `C` عند آخر نقطة بدل النقر على نقطة البداية."),

  H1("٢. دليل طبقات العمل"),
  P("عند فتح ملف DXF تكون الطبقة الحالية `10-FIELD-BOUNDARY`، فتبدأ برسم حدود الحقل مباشرة. للرسم على طبقة أخرى اخترها من قائمة الطبقات.", { after: 160 }),
  table([2050, 2050, 1950, 1800, 1788], ["الطبقة", "المعنى", "الخط والسماكة (مم)", "ارسم بـ", "ما تستفيده"],
    layers.map(r => [r[0], tick(r[1]), r[2], tick(r[3]), r[4]]), 0),

  H2("طبقات يملؤها البرنامج تلقائيًا (لا ترسم عليها يدويًا)"),
  table([4200, 5438], ["الطبقة", "المحتوى"], auto, 0),

  H1("٣. أوامر تختصر الوقت"),
  bullet("`PEDIT` ثم `M` ثم `J`: يجمع خطوط Line متصلة رسمتها سابقًا في Polyline واحدة."),
  bullet("`LIST`: يعطي طول أي كائن أو مساحته مباشرة."),
  bullet("`QSELECT`: يختار كل كائنات طبقة معينة (كل المنقطات مثلًا)، ثم تقرأ الطول من Properties."),
  bullet("`LTSCALE`: إن ظهرت الخطوط المتقطعة متصلة عند التكبير الشديد، صغّر قيمته (5 أو 2)."),
  bullet("`LWDISPLAY`: لإظهار السماكات على الشاشة أو إخفائها."),
  bullet("`IMAGEADJUST`: لتعديل تبهيت الصورة وسطوعها وتباينها."),
  note("لماذا هذه القواعد مهمة؟ كل PLINE مغلقة تصبح في ArcGIS مضلعًا بمساحة، وكل PLINE مفتوحة خطًا بطول، مصنّفة حسب الطبقة. الرسم الصحيح الآن يجعل الانتقال إلى GIS عملية آلية."),

  H1("٤. الانتقال من AutoCAD إلى ArcGIS"),
  note("شرط أساسي: أن يكون التصدير من GeoTrace بوضع «الإسناد الجغرافي UTM». في وضع «مقياس فقط» تكون الإحداثيات محلية تبدأ من (0,0)، فلا تنطبق على أي خريطة في ArcGIS."),

  H2("الطريق المختصر: زر واحد في GeoTrace"),
  step("في AutoCAD: `SAVEAS` واحفظ الرسم بصيغة DXF (لا DWG) بالاسم نفسه وفي مجلد المخرجات نفسه، بجانب ملف `.prj`."),
  step("في GeoTrace: تبويب التصدير ← «تحويل رسم DXF إلى ArcGIS…» (أو من قائمة ملف)، واختر الملف."),
  step("ينشأ مجلد `GIS_اسم-الرسم` فيه Shapefile لكل طبقة: `_ln` للخطوط، `_pg` للمضلعات، `_pt` للنقاط، مع ملف `_summary.csv` يلخّص الأطوال والمساحات والأعداد لكل طبقة."),
  step("في ArcGIS أو QGIS: اسحب ملفات `.shp` إلى الخريطة مباشرة. كل شيء في موقعه ونظام إحداثياته، دون أي خطوات إضافية."),
  table([2200, 2300, 5138], ["في الرسم", "يصبح في GIS", "حقول الجدول"], [
    ["PLINE مغلقة", "مضلع `_pg`", "المساحة م² وهكتار، المحيط"],
    ["PLINE مفتوحة، LINE، ARC", "خط `_ln`", "الطول بالمتر"],
    ["CIRCLE", "نقطة `_pt` في المركز", "نصف القطر ومساحة الدائرة والإحداثيات (للآبار والرشاشات والأشجار)"],
    ["POINT، Block", "نقطة `_pt`", "اسم الكتلة والإحداثيات"],
  ].map(r => r.map(tick))),
  P("كل الجداول تحمل أيضًا اسم الطبقة ووصفها العربي. النصوص والتهشير والأبعاد لا تُحوَّل، وطبقات الصورة والشبكة والمقياس تُستثنى تلقائيًا. والطرق اليدوية التالية مفيدة إن أردت التحكم الكامل.", { after: 160 }),

  H2("أ. الحفظ في AutoCAD"),
  step("بعد الانتهاء من الرسم: `SAVEAS` واحفظ بصيغة DWG في مجلد المخرجات نفسه وبالاسم نفسه، مثل `Srghaya.dwg`."),
  step("تأكد من وجود ملف `Srghaya.prj` بجانبه بالاسم نفسه (ينشئه GeoTrace). هذا الملف هو الذي يخبر ArcGIS بنظام الإحداثيات، فلا تغيّر اسم أحدهما دون الآخر."),
  step("أبقِ الصورة `Srghaya_trace.png` وملفي `.pgw` و`.prj` الخاصين بها في المجلد نفسه."),

  H2("ب. الفتح في ArcGIS Pro"),
  step("Map ← Add Data، واختر `Srghaya.dwg`. يظهر كمجموعة CAD فيها: `Point` و`Polyline` و`Polygon` و`Annotation`."),
  step("أضف الصورة `Srghaya_trace.png` أيضًا، فتنطبق تحت الرسم في موقعها مباشرة. أضف خريطة أساس (Basemap) للتحقق من الموقع."),
  step("كل معلم يحمل حقلًا اسمه `Layer` يساوي اسم طبقته في AutoCAD. هذا مفتاح الفصل."),
  step("لاستخراج طبقة مستقلة: أداة Export Features، وفي Filter اكتب `Layer = '41-IRR-MAIN'`، والمخرج Shapefile أو Feature Class في Geodatabase. كرر لكل طبقة تحتاجها."),
  step("لحساب الأطوال والمساحات في الجدول: أضف حقلًا رقميًا ثم أداة Calculate Geometry Attributes (Length أو Area بالمتر)."),
  bullet("الخطوط المفتوحة تأتي في `Polyline`، والأشكال المغلقة (PLINE مغلقة، CIRCLE) تأتي في `Polygon` أيضًا، فخذ المساحات من `Polygon`."),
  bullet("لتحويل الرسم كاملًا دفعة واحدة إلى Geodatabase: أداة `CAD To Geodatabase`."),
  bullet("إن لم يُقرأ نظام الإحداثيات (ظهر الرسم بعيدًا أو برسالة Unknown Coordinate System): أداة `Define Projection` على ملف DWG، واختر WGS 1984 UTM Zone 37N (أو المنطقة المذكورة في تقرير GeoTrace)."),

  H2("ج. ArcMap (الإصدار 10.x)"),
  step("Add Data ← افتح `Srghaya.dwg` ← أضف `Polyline` و`Polygon`."),
  step("Definition Query بالشرط `Layer = '44-IRR-DRIP'` لعرض طبقة واحدة، ثم Data ← Export Data إلى Shapefile."),

  H2("د. QGIS (مجاني)"),
  step("Layer ← Add Layer ← Add Vector Layer، واختر ملف DXF (QGIS يقرأ DXF أفضل من DWG). يسألك عن أنواع الهندسة: اختر الخطوط والنقاط."),
  step("حدد نظام الإحداثيات يدويًا: زر يمين على الطبقة ← Layer CRS ← Set Layer CRS ← `EPSG:32637` (أو المنطقة الصحيحة)."),
  step("فلترة بحقل `Layer` ثم Export ← Save Features As ← Shapefile."),
  bullet("في QGIS تُقرأ الـ PLINE المغلقة كخطوط؛ لتحويلها إلى مضلعات بمساحات استخدم أداة `Lines to polygons`."),

  H2("هـ. AutoCAD Map 3D أو Civil 3D (إن توفّر)"),
  P("الأمر `MAPEXPORT` يصدّر طبقات مختارة مباشرة إلى Shapefile مع إمكانية إضافة حقول، دون المرور بـ ArcGIS."),

  H1("٥. قائمة تحقق قبل التصدير إلى ArcGIS"),
  bullet("التصدير من GeoTrace تم بوضع الإسناد الجغرافي، وقيمة RMSE في التقرير مقبولة."),
  bullet("كل كائن على طبقته الصحيحة، ولا شيء على الطبقة `0`."),
  bullet("المساحات مرسومة بـ PLINE مغلقة، والخطوط بـ PLINE لا بـ LINE."),
  bullet("ملف DWG وملف `.prj` بالاسم نفسه في المجلد نفسه."),
];

const doc = new Document({
  creator: "د. أيمن حجازي",
  title: "GCSAR GeoTrace - دليل الطبقات والانتقال إلى ArcGIS",
  styles: { default: { document: { run: { font: FONT, size: 22 } } } },
  numbering: { config: [
    { reference: "bul", levels: [{ level: 0, format: LevelFormat.BULLET, text: "◂", alignment: AlignmentType.LEFT,
      style: { paragraph: { indent: { start: 500, hanging: 300 } } } }] },
    { reference: "num", levels: [{ level: 0, format: LevelFormat.DECIMAL, text: "%1.", alignment: AlignmentType.LEFT,
      style: { paragraph: { indent: { start: 500, hanging: 360 } } } }] },
  ] },
  sections: [{
    properties: { page: { margin: { top: 1200, bottom: 1100, left: 1134, right: 1134 } } },
    footers: { default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.CENTER, children: [
      new TextRun({ text: "GCSAR GeoTrace  |  ", font: FONT, size: 16, color: "888888" }),
      new TextRun({ children: [PageNumber.CURRENT], font: FONT, size: 16, color: "888888" }),
    ] })] }) },
    children,
  }],
});

// قوائم مرقّمة مستقلة لكل قسم: إعادة بدء الترقيم عند كل H2
Packer.toBuffer(doc).then(b => { fs.writeFileSync("GeoTrace_Layers_ArcGIS_Guide.docx", b); console.log("written"); });
