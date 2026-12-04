// Adds a props type to function components whose props parameter is an untyped object pattern.
// Types come from the prop name / default value (on* -> handler, is*/show*/can*/open -> boolean, children -> ReactNode,
// className/id/title -> string, literal defaults -> their type); everything is optional unless used without a default.
// Usage: node prop-types.cjs <file...>
const fs = require("fs");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const generate = require("@babel/generator").default;
const t = require("@babel/types");
const prettier = require("prettier");

function typeFor(name, defaultValue) {
  if (defaultValue) {
    if (t.isBooleanLiteral(defaultValue)) return "boolean";
    if (t.isStringLiteral(defaultValue)) return /^(maxWidth|size|variant|align|position|orientation|mode)$/.test(name) ? "string" : "string";
    if (t.isNumericLiteral(defaultValue) || (t.isUnaryExpression(defaultValue) && t.isNumericLiteral(defaultValue.argument))) return "number";
    if (t.isArrayExpression(defaultValue)) return "any[]";
    if (t.isObjectExpression(defaultValue)) return "Record<string, any>";
  }
  if (name === "children" || /Content$/.test(name) && !/^on/.test(name) || name === "trigger" || name === "icon") return "React.ReactNode";
  if (/^on[A-Z]/.test(name)) return "(...args: any[]) => any";
  if (/^(open|disabled|readOnly|loading|initialLoading)$/.test(name) || /^(is|show|can|has|should|allow)[A-Z]/.test(name)) return "boolean";
  if (/^(className|id|title|description|placeholder|label|href|type|mode|token|redirectUri|activeTab|itemName|detailKey|value)$/.test(name)) return name === "value" ? "any" : "string";
  if (/(Id|Name|Label|Text|Url)$/.test(name)) return "string";
  if (/(Count|Page|Pages|Size|Total|Number|Index)$/.test(name) || /^(total|page|pageSize|number|currentPage|totalPages|totalItems)$/.test(name)) return "number";

  return "any";
}

function isComponentName(name) {
  return /^[A-Z]/.test(name);
}

(async () => {
  for (const file of process.argv.slice(2)) {
    const code = fs.readFileSync(file, "utf8");
    const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx", "typescript"] });
    let changed = false;
    traverse(ast, {
      Function(p) {
        let name = p.node.id?.name;
        if (!name && p.parentPath.isVariableDeclarator()) name = p.parentPath.node.id.name;
        if (!name || !isComponentName(name)) return;
        const param = p.node.params[0];
        if (!t.isObjectPattern(param) || param.typeAnnotation) return;
        const members = [];
        let hasRest = false;
        for (const prop of param.properties) {
          if (t.isRestElement(prop)) { hasRest = true; continue; }
          if (!t.isIdentifier(prop.key) || prop.computed) continue;
          const defaultValue = t.isAssignmentPattern(prop.value) ? prop.value.right : null;
          members.push(`${prop.key.name}?: ${typeFor(prop.key.name, defaultValue)};`);
        }
        const typeSource = `{ ${members.join(" ")}${hasRest ? " [key: string]: any;" : ""} }`;
        const parsed = parser.parse(`let x: ${typeSource};`, { sourceType: "module", plugins: ["typescript"] });
        param.typeAnnotation = parsed.program.body[0].declarations[0].id.typeAnnotation;
        changed = true;
      }
    });
    if (!changed) continue;
    let output = generate(ast, { jsescOption: { minimal: true } }).code;
    if (/React\./.test(output) && !/import \* as React from "react"/.test(output)) output = `import * as React from "react";\n` + output;
    fs.writeFileSync(file, await prettier.format(output, { parser: "babel-ts", printWidth: 120, trailingComma: "none", arrowParens: "avoid" }));
  }
})();
