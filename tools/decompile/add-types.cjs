// Adds TypeScript prop types to converted shadcn-style components.
// Usage: node add-types.cjs <inFile> <outFile> '<json: { FunctionName: "TypeScript type", ... }>' ['<json extra imports>']
// The first parameter of each named function gets the given type annotation; `import * as React from "react"`
// is added when a type mentions React.
const fs = require("fs");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const generate = require("@babel/generator").default;
const t = require("@babel/types");

const [, , inFile, outFile, typesJson, importsJson] = process.argv;
const types = JSON.parse(typesJson);
const extraImports = importsJson ? JSON.parse(importsJson) : [];
const code = fs.readFileSync(inFile, "utf8");
const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx", "typescript"] });
const used = new Set();

function parseType(source) {
  const file = parser.parse(`let x: ${source};`, { sourceType: "module", plugins: ["typescript", "jsx"] });
  return file.program.body[0].declarations[0].id.typeAnnotation;
}

traverse(ast, {
  Function(p) {
    let name = p.node.id?.name;
    if (!name && p.parentPath.isVariableDeclarator()) name = p.parentPath.node.id.name;
    if (!name || !(name in types)) return;
    const param = p.node.params[0];
    if (!param) return;
    const target = t.isAssignmentPattern(param) ? param.left : param;
    target.typeAnnotation = parseType(types[name]);
    used.add(name);
  }
});

const missing = Object.keys(types).filter(name => !used.has(name));
if (missing.length) console.error("no function for: " + missing.join(", "));
const needsReact = Object.values(types).some(type => /\bReact\./.test(type));
const hasReactImport = ast.program.body.some(
  node => t.isImportDeclaration(node) && node.source.value === "react" && node.specifiers.some(s => t.isImportNamespaceSpecifier(s))
);
const header = [];
if (needsReact && !hasReactImport) header.push(`import * as React from "react";`);
header.push(...extraImports);
const output = header.join("\n") + "\n" + generate(ast, { jsescOption: { minimal: true } }).code;
(async () => {
  const prettier = require("prettier");
  fs.writeFileSync(
    outFile,
    await prettier.format(output, { parser: "babel-ts", printWidth: 120, trailingComma: "none", arrowParens: "avoid" })
  );
})();
