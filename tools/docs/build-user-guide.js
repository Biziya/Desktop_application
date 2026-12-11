// Builds the Word user guide from the screenshots in docs/<images folder>.
// Needs Node and the docx package: npm install docx@9.5.1 (in any folder), then
//   node tools/docs/build-user-guide.js <repository root> [images folder] [output file name]
// Defaults: docs/guide-images-annotated (made by tools/docs/annotate-guide-images.ps1) and
// docs/Gamma-Core-Log-User-Guide-v2.docx. docs/README.md still holds the earlier (v1) wording.
// Open the result in Word once and update the table of contents (right-click > Update Field), then save.
const fs = require("fs");
const path = require("path");
const {
  Document, Packer, Paragraph, TextRun, HeadingLevel, ImageRun, Table, TableRow, TableCell, WidthType,
  ShadingType, AlignmentType, LevelFormat, TableOfContents, PageBreak, BorderStyle, Footer, PageNumber,
} = require("docx");

const root = process.argv[2];
const imagesDir = process.argv[3] || "guide-images-annotated";
const outName = process.argv[4] || "Gamma-Core-Log-User-Guide-v2.docx";
const img = (name) => path.join(root, "docs", imagesDir, name);
const FONT = "Segoe UI";
const CONTENT_WIDTH = 9026; // A4 with 1" margins, DXA

function pngSize(file) {
  const b = fs.readFileSync(file);
  return { w: b.readUInt32BE(16), h: b.readUInt32BE(20) };
}

function picture(name, caption, maxWidthPx = 600) {
  const { w, h } = pngSize(img(name));
  const width = Math.min(maxWidthPx, w);
  const height = Math.round((h * width) / w);
  return [
    new Paragraph({
      alignment: AlignmentType.CENTER,
      spacing: { before: 120, after: 60 },
      keepNext: true,
      children: [new ImageRun({ type: "png", data: fs.readFileSync(img(name)), transformation: { width, height },
        altText: { title: caption, description: caption, name } })],
    }),
    new Paragraph({
      alignment: AlignmentType.CENTER,
      spacing: { after: 200 },
      children: [new TextRun({ text: caption, italics: true, size: 18, color: "555555" })],
    }),
  ];
}

const p = (text, opts = {}) => new Paragraph({ spacing: { after: 120 }, ...opts, children: runs(text) });

// **bold** inline markup
function runs(text) {
  return text.split(/(\*\*[^*]+\*\*)/).filter(Boolean).map((part) =>
    part.startsWith("**") ? new TextRun({ text: part.slice(2, -2), bold: true }) : new TextRun(part));
}

const bullet = (text) => new Paragraph({ numbering: { reference: "bullets", level: 0 }, spacing: { after: 60 }, children: runs(text) });
let listId = 0;
function steps(items) {
  const ref = `steps${listId++}`;
  numberingConfigs.push({ reference: ref, levels: [{ level: 0, format: LevelFormat.DECIMAL, text: "%1.", alignment: AlignmentType.LEFT,
    style: { paragraph: { indent: { left: 540, hanging: 360 } } } }] });
  // The last step gets extra space after it, so the list stands apart from what follows.
  return items.map((t, i) => new Paragraph({ numbering: { reference: ref, level: 0 },
    spacing: { after: i === items.length - 1 ? 240 : 80 }, children: runs(t) }));
}
const numberingConfigs = [
  { reference: "bullets", levels: [{ level: 0, format: LevelFormat.BULLET, text: "•", alignment: AlignmentType.LEFT,
    style: { paragraph: { indent: { left: 540, hanging: 360 } } } }] },
];

const border = { style: BorderStyle.SINGLE, size: 4, color: "C9CED6" };
const borders = { top: border, bottom: border, left: border, right: border };
function table(header, rows, widths = [2600, CONTENT_WIDTH - 2600]) {
  const cell = (text, isHeader, i) => new TableCell({
    borders,
    width: { size: widths[i], type: WidthType.DXA },
    shading: isHeader ? { fill: "E8EEF8", type: ShadingType.CLEAR, color: "auto" } : undefined,
    margins: { top: 60, bottom: 60, left: 100, right: 100 },
    children: [new Paragraph({ children: isHeader ? [new TextRun({ text, bold: true })] : runs(text) })],
  });
  return new Table({
    width: { size: CONTENT_WIDTH, type: WidthType.DXA },
    columnWidths: widths,
    rows: [
      new TableRow({ tableHeader: true, children: header.map((t, i) => cell(t, true, i)) }),
      ...rows.map((r) => new TableRow({ children: r.map((t, i) => cell(t, false, i)) })),
    ],
  });
}
const spacer = () => new Paragraph({ spacing: { after: 120 }, children: [] });
// A table with a blank line before and after it.
const spaced = (t) => [spacer(), t, spacer()];
// "Tip:" / "Note:" lines: a bold label, then the text.
const tip = (text) => p(`**Tip:** ${text}`);
const note = (text) => p(`**Note:** ${text}`);

// One-cell warning box: amber fill, red border, bold label, then paragraphs and bullets at normal size.
function warningBox(label, body) {
  const red = { style: BorderStyle.SINGLE, size: 12, color: "E02424" };
  const inner = body.map((b) => (b.startsWith("• ")
    ? new Paragraph({ numbering: { reference: "bullets", level: 0 }, spacing: { after: 60 }, children: runs(b.slice(2)) })
    : new Paragraph({ spacing: { after: 100 }, children: runs(b) })));
  return spaced(new Table({
    width: { size: CONTENT_WIDTH, type: WidthType.DXA },
    columnWidths: [CONTENT_WIDTH],
    rows: [new TableRow({ children: [new TableCell({
      borders: { top: red, bottom: red, left: red, right: red },
      width: { size: CONTENT_WIDTH, type: WidthType.DXA },
      shading: { fill: "FFF4E5", type: ShadingType.CLEAR, color: "auto" },
      margins: { top: 140, bottom: 100, left: 180, right: 180 },
      children: [
        new Paragraph({ spacing: { after: 100 }, keepNext: true,
          children: [new TextRun({ text: label, bold: true, color: "B91C1C" })] }),
        ...inner,
      ],
    })] })],
  }));
}
const h1 = (t) => new Paragraph({ heading: HeadingLevel.HEADING_1, children: [new TextRun(t)] });
const h2 = (t) => new Paragraph({ heading: HeadingLevel.HEADING_2, children: [new TextRun(t)] });

const children = [
  new Paragraph({ heading: HeadingLevel.TITLE, children: [new TextRun("Gamma Core Log")] }),
  new Paragraph({ spacing: { after: 80 }, children: [new TextRun({ text: "User Guide", size: 32, color: "2563EB" })] }),
  new Paragraph({ spacing: { after: 320 }, children: [new TextRun({ text: "Application version 1.3.0 · November 2026", color: "555555" })] }),
  p("Gamma Core Log records gamma readings from a CT007 probe along a drillhole. You pick (or create) a drillhole, press **Start**, and right-click once for every depth interval."),
  p("Each capture averages the detector's readings over a few seconds. The result becomes one row in the table. Your readings stay on the laptop until you export them and upload them to the central database."),
  p("Need help inside the app? Press F1, or click the **?** button at the top right of any page. Help opens at the page you are on."),
  new TableOfContents("Contents", { hyperlink: true, headingStyleRange: "1-2" }),
  new Paragraph({ children: [new PageBreak()] }),

  h1("1. Before you start"),
  p("Do these two steps before you measure. They make sure the CT008 app is recording your CT007, so Gamma Core Log has readings to use."),
  ...steps([
    "Open the **CT008** app (by Gamma Guard). In CT008, connect to your **CT007** device, then click **Start Data Logging**.",
    "Start **Gamma Core Log**. It opens on **Core Information**.",
  ]),
  ...picture("gg-main.png", "CT008 with the CT007 connected: ① Connect  ② Status  ③ Start Data Logging", 520),

  h1("2. Core Information"),
  p("This is the first page you see when Gamma Core Log opens. Pick the drillhole and check that the laptop is ready to measure."),
  ...warningBox("⚠ Important — check the database paths before you start", [
    "Before you press **Start** on the **Measurement** page, look at **Device Status** and confirm that both SQLite database paths are correct. (A SQLite database is the file where readings are stored.)",
    "• **Measurement SQLite Database** — where Gamma Core Log saves your readings.",
    "• **CT008 SQLite Database** — the database the CT008 app is writing to (usually a file ending in .sqlite).",
    "Each one must show **Available** in green, and the path must point to the database for this session, not an old or test folder.",
    "If a path is wrong or missing, click **Change Database** (or **Select Database**) and pick the correct file, then click **Retry**. If you measure with the wrong database, readings may be missing or saved to the wrong place.",
  ]),
  ...picture("core-information.png", "Core Information: ① Existing / New and Drillhole  ② Save & Continue  ③ Database paths, Retry and Change Database"),
  ...steps([
    "Leave **Existing** selected. In the **Drillhole** box, type part of the Hole ID, then pick it (press Enter, or click it).",
    "Check **Operator** and add any **Notes**.",
    "Look at **Device Status**. Everything should be green, and both database paths should be correct.",
    "Click **Save & Continue**. The **Measurement** page opens.",
  ]),
  ...spaced(table(["Field / button", "What it does"], [
    ["Existing / New", "Chooses where the drillhole comes from. **Existing** picks one from the list; **New** creates one that is not in the list yet (section 3)."],
    ["Drillhole", "Type part of the Hole ID, then pick it (Enter, or click). Drillholes you already measured come first; **Local** marks one created on this computer."],
    ["Project / Campaign", "Shows the project and campaign of the drillhole. In **New**, you choose them yourself."],
    ["Operator / Notes", "Records your name (filled in from your Windows account) and any remarks. Both are saved with every reading."],
    ["Device Status", "Shows if the laptop is ready: green means ready, and red or amber says what to fix (**Retry** checks again). Check that both SQLite database paths are correct before measuring."],
    ["Select / Change Database", "Lets you pick the CT008 database yourself if the app cannot find it."],
    ["Save & Continue", "Saves your choice and opens the **Measurement** page. It is the only save button; in **New**, it creates the drillhole first."],
  ])),
  ...picture("device-status-problem.png", "Device Status explaining a problem: ① the status  ② what is wrong", 520),
  note("Red or amber in **Device Status** means something needs fixing. Read the message, fix the problem, then click **Retry**."),

  h1("3. Creating a new drillhole"),
  p("Use this when the drillhole is not in the list yet, for example a new hole that has not reached the central collar list."),
  ...steps([
    "Click **New** in the **Existing / New** switch above the Drillhole box. Any drillhole you had picked is cleared.",
    "Type the **Drillhole ID**.",
    "Pick the **Project** and the **Campaign** from their lists.",
    "If yours is not in a list, choose **+ Add new project** (or **+ Add new campaign**) and type it. Click **×** to go back to the list.",
    "Click **Save & Continue**. In one step, the drillhole is created and selected, and the **Measurement** page opens.",
  ]),
  p("**Drillhole ID**, **Project** and **Campaign** are all required. **Save & Continue** stays disabled until all three are filled in, and an empty box shows what is missing. Spaces at the start and end are removed."),
  ...picture("new-drillhole.png", "New mode: Drillhole ID and Project filled in, Campaign still missing: ① New  ② the empty Campaign field"),
  p("If the Drillhole ID already exists (in any letter case), the app tells you. Click **switch to Existing to select it** to pick that drillhole instead."),
  p("A new Project or Campaign that already exists in another letter case (for example zoovch next to Zoovch) is refused too. Pick it from the list instead."),
  note("A new drillhole is stored on this computer only, also when the app is offline. It is never sent to the central drillhole list."),
  p("It shows a **Local** tag in the list and is still there after a restart. Any new Project or Campaign you typed appears in the lists straight away."),
  p("If you switch back to **Existing** after typing something, the app first asks **Discard new drillhole?**. **Discard** drops it; **Keep editing** keeps you in New."),

  h1("4. Measurement"),
  p("This is where you measure the drillhole, one depth interval at a time. You come here after **Save & Continue** on Core Information."),
  p("Readings are shown in CPS (counts per second — how many gamma hits the probe detects each second)."),
  ...picture("measurement.png", "Measurement: ① Start / Stop  ② Live value with the CPS / CPM switch  ③ eye icon and threshold line  ④ countdown"),
  ...steps([
    "Enter **Starting Depth (m)** and **Step (cm)**.",
    "If you want an alarm, set **Threshold (CPS)**. This is optional.",
    "Press **Start**.",
    "Lower the probe to the interval. Then right-click anywhere on the **Measurement** page.",
    "Wait while the countdown runs; readings are collected during it (default 5 s). To change the time, click the countdown and set 2–10 s.",
    "When the countdown ends, a row is added to the table and the starting depth moves on by one step. Right-click for the next interval.",
    "Press **Stop** when you are done.",
  ]),
  note("Right-click only captures on the **Measurement** page. On every other page, a right-click does nothing to the table, and readings from the device are ignored."),
  p("If you leave the Measurement page while a capture is running, that capture is cancelled and nothing is saved. Measuring stays switched on, so come back and right-click again."),
  ...spaced(table(["Item", "What it does"], [
    ["Live", "Shows the newest reading from the detector, updated every second while you are on this page (— when there is no recent reading). It is the boxed value above the graph, left of the eye icon."],
    ["CPS / CPM", "Switches the unit of the Live value. CPM (counts per minute) = CPS × 60; your choice is kept until you close the app."],
    ["Graph", "Shows one bar per interval: depth along the bottom, CPS up the side."],
    ["Threshold line", "Draws the alarm threshold as a dashed red line across the graph, before, during and after measuring. The eye icon above the graph shows it (open eye) or hides it (crossed-out eye)."],
    ["Bell", "Shows the alarm state: red when the last reading was above the threshold. Click it to mute or unmute."],
    ["Table", "Lists No, From, To, Step, Date and CPS of every interval. Click ✕ to delete a row (after confirming)."],
    ["Export CSV", "Saves the table as a CSV file (a plain table file that spreadsheets can open) for the **Upload Data** page. The file also holds each capture's sample count."],
    ["New Measurement", "Closes this drillhole, so you can enter the next one in **Core Information**. Saved data is kept."],
  ])),
  ...picture("measuring.png", "A capture in progress", 520),

  h1("5. Monitoring"),
  p("Use this page to watch live readings from every detector connected in CT008."),
  ...steps([
    "Click a detector row to see its details.",
    "To take a sample, click **Take sample**. It skips the next reading and averages the five after it.",
  ]),
  ...picture("monitoring.png", "Monitoring: ① detector row  ② Take sample"),

  h1("6. Upload Data"),
  p("Use this page to send an exported CSV file to the central database. This is the only way your readings reach it."),
  p("You need to be online: look for the green dot in the sidebar."),
  ...steps([
    "Click **Import CSV** and choose the file you exported from the **Measurement** page.",
    "Check the rows. Click ✕ to drop one you do not want.",
    "Click **Upload Data**.",
  ]),
  note("Uploading the same file twice stores it once."),
  ...picture("upload-data.png", "Upload Data: ① Import CSV  ② ✕ to drop a row  ③ Upload Data"),

  h1("7. Data Viewer"),
  p("Use this page to see what has been uploaded to the central database."),
  ...steps([
    "Pick a drillhole. Its uploaded readings are listed by depth.",
    "Click **Refresh** to load the latest data.",
  ]),
  ...picture("data-viewer.png", "Data Viewer: ① Drillhole  ② Refresh"),

  h1("8. Help and keyboard shortcuts"),
  p("Help explains every page inside the app. Open it whenever you are not sure what a field or button does."),
  ...steps([
    "Press F1, or click the **?** button at the top right of the page. Help slides in from the right edge of the window and opens at the page you are on.",
    "Press F1 again to close it.",
  ]),
  p("Help follows you when you change page. Each page's help has the same parts:"),
  bullet("what the page is for"),
  bullet("**Before you start**"),
  bullet("a picture with numbered markers"),
  bullet("**Steps**"),
  bullet("**Buttons and fields** (the numbers match the markers)"),
  bullet("**Troubleshooting**"),
  spacer(),
  p("To find your way around Help:"),
  bullet("Search finds text on every page."),
  bullet("The page list at the top switches page."),
  bullet("The **On this page** links jump to a part."),
  bullet("Click the picture to see it larger."),
  bullet("Drag Help's left edge to make it wider. The width is remembered."),
  spacer(),
  p("The app has no tooltips (small pop-up hints). What each field and button does is in **Buttons and fields**. The **Keyboard shortcuts** entry also lists the controls found on every page: the sidebar, the header and Help itself."),
  tip("On the Measurement page, Help does not dim the page or close when you click outside it, so you can keep measuring with Help open. Right-click on the page still captures (right-click inside Help does not)."),
  ...picture("help-drawer.png", "Help, opened on the Measurement page: ① Help panel  ② close  ③ F1 / Esc hint"),
  ...spaced(table(["Keys", "What it does"], [
    ["F1", "Opens Help at the page you are on, or closes it. Works on every page, whatever has the keyboard focus."],
    ["? button", "Opens or closes Help, like F1. It is highlighted while Help is open."],
    ["Esc", "Closes an enlarged picture, then Help."],
    ["Ctrl+F", "Jumps to the Help search box, while Help is open."],
    ["Right-click", "Captures one interval — on the Measurement page only, after Start, and not inside Help."],
    ["Enter / Esc", "Saves / cancels in the capture duration editor."],
    ["↑ ↓ Enter", "Moves through the list in the Drillhole box and picks a drillhole."],
  ])),

  h1("9. When something goes wrong"),
  p("Most problems have a quick fix. Find what you see in the left column, then follow the advice on the right."),
  ...spaced(table(["Problem", "What to do"], [
    ["Device Status is red for Bluetooth", "Check that the probe is on and paired. Any CT007 name (CT007-M, CT007-T …) is accepted."],
    ["\"No samples were received\" after a capture", "Check the probe in CT008: this message means CT008 is not recording it. Then try again."],
    ["Right-click does nothing", "Go to the Measurement page and press Start first. Right-click only captures there, after Start."],
    ["Save & Continue is greyed out in New", "Fill in Drillhole ID, Project and Campaign. The red box shows what is missing or already exists."],
    ["Sidebar shows Offline", "Keep measuring; it still works when the backend (the central server) cannot be reached. Upload later."],
  ], [3200, CONTENT_WIDTH - 3200])),
  p("Your measurements are stored per Windows user in %LocalAppData%\\CT007_Measurement_Studio\\measurements.db."),
];

const doc = new Document({
  creator: "Gamma Core Log",
  title: "Gamma Core Log — User Guide",
  styles: {
    default: { document: { run: { font: FONT, size: 21 } } },
    paragraphStyles: [
      { id: "Title", name: "Title", basedOn: "Normal", run: { font: FONT, size: 52, bold: true, color: "111827" },
        paragraph: { spacing: { before: 0, after: 60 }, keepNext: true } },
      { id: "Heading1", name: "Heading 1", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 32, bold: true, color: "1E3A8A" },
        paragraph: { spacing: { before: 360, after: 160 }, keepNext: true, outlineLevel: 0 } },
      { id: "Heading2", name: "Heading 2", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 26, bold: true, color: "1E3A8A" },
        paragraph: { spacing: { before: 240, after: 120 }, keepNext: true, outlineLevel: 1 } },
    ],
  },
  numbering: { config: numberingConfigs },
  sections: [{
    properties: { page: { margin: { top: 1440, bottom: 1440, left: 1440, right: 1440 } } },
    footers: { default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.CENTER,
      children: [new TextRun({ text: "Gamma Core Log User Guide · page ", size: 16, color: "777777" }),
        new TextRun({ children: [PageNumber.CURRENT], size: 16, color: "777777" })] })] }) },
    children,
  }],
});

Packer.toBuffer(doc).then((buf) => {
  const out = path.join(root, "docs", outName);
  fs.writeFileSync(out, buf);
  console.log("wrote", out, buf.length, "bytes");
});
