// Prints every short (minified) binding of a file with its label, declaration line and a few usage lines,
// to write rename maps without reading the whole file.  Usage: node decls.cjs <file> [maxRefs=2]
const fs = require("fs");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const t = require("@babel/types");

const [, , file, maxRefsArg] = process.argv;
const maxRefs = Number(maxRefsArg ?? 2);
const code = fs.readFileSync(file, "utf8");
const lines = code.split("\n");
const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx", "typescript"] });

function labelOf(path) {
  const names = [];
  for (let p = path; p; p = p.parentPath) {
    if (p.isProgram()) break;
    let name = null;
    if (p.isFunctionDeclaration() || p.isClassDeclaration()) name = p.node.id?.name;
    else if ((p.isFunctionExpression() || p.isArrowFunctionExpression()) && p.parentPath.isVariableDeclarator()) name = p.parentPath.node.id.name;
    else if ((p.isFunctionExpression() || p.isArrowFunctionExpression()) && p.parentPath.isObjectProperty() && t.isIdentifier(p.parentPath.node.key)) name = p.parentPath.node.key.name;
    else if (p.isClassMethod() || p.isObjectMethod()) name = t.isIdentifier(p.node.key) ? p.node.key.name : null;
    if (name) names.unshift(name);
  }
  return names.length ? names.join(">") : "*";
}

const out = [];
const seen = new Set();
traverse(ast, {
  Scope(p) {
    for (const [name, binding] of Object.entries(p.scope.bindings)) {
      if (seen.has(binding)) continue;
      seen.add(binding);
      if (binding.kind === "module") continue;
      if (!(name.length <= 2 || /^Comp[A-Z]?[a-z]?\d*$/.test(name))) continue;
      const label = labelOf(binding.path.isProgram() ? binding.path : binding.path.parentPath ?? binding.path);
      const line = binding.identifier.loc.start.line;
      const refs = binding.referencePaths.slice(0, maxRefs).map(r => `      L${r.node.loc.start.line}: ${lines[r.node.loc.start.line - 1].trim().slice(0, 140)}`);
      out.push({ label, name, line, text: `${label} :: ${name} (${binding.kind}) L${line}: ${lines[line - 1].trim().slice(0, 150)}\n${refs.join("\n")}` });
    }
  }
});
out.sort((a, b) => a.line - b.line);
console.log(out.map(o => o.text).join("\n"));
