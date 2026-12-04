const fs = require("fs");
const file = __dirname + "/dbdelta.mjs";
const lines = fs.readFileSync(file, "utf8").split("\n");
const i = lines.findIndex(l => l.includes("$1-#####"));
lines[i] = '      return v.replace(/(\\d{4})-\\d{5}\\b/g, "$1-#####").replaceAll(`-${tag}`, "-{{S}}").replaceAll(`${tag}{{S}}`, "{{S}}")';
fs.writeFileSync(file, lines.join("\n"));
console.log(lines[i]);
