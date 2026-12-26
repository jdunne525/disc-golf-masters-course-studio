// Serves a GlideLine Studio course document as /__doc.json (with CORS) for the headless tree
// export page. The page itself is served by the GlideLine vite dev server (port 5199) so its
// /src TypeScript modules resolve; this server only supplies the document bytes.
//
//   node serve-doc.cjs [courseDocument.json]
//
// Default document: the Thunder Hollow course in this repository's maps/ folder.
const http = require("http");
const fs = require("fs");
const path = require("path");

const DOC = process.env.DGM_STUDIO_DOC || process.argv[2] ||
  "G:/work/git/DiscGolfMasters_CourseStudio/maps/thunder-hollow.dgcourse (1).json";
const docBytes = fs.readFileSync(DOC);

const server = http.createServer((req, res) => {
  if (req.url === "/__doc.json") {
    res.writeHead(200, { "Content-Type": "application/json", "Access-Control-Allow-Origin": "*" });
    res.end(docBytes);
    return;
  }
  res.writeHead(404); res.end("no");
});
server.listen(8791, "127.0.0.1", () => console.log(`doc server on 8791 serving ${DOC}`));