const fs = require("fs");
const path = require("path");
const { parse } = require("jsonc-parser");

const translationsDir = "Translations";
const possibleStatuses = ["ready", "partial", "outdated", "planned"];
let hasErrors = false;

if (!fs.existsSync(translationsDir)) {
    console.error("Папка Translations не найдена");
    process.exit(1);
}


function checkAllJson(dir) {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const fullPath = path.join(dir, entry.name);

        if (entry.isDirectory()) {
            checkAllJson(fullPath);
        } else if (entry.name.endsWith(".json")) {
            try {
                let content = fs.readFileSync(fullPath, "utf8");
                const errors = [];
                parse(content, errors, { disallowComments: false, allowTrailingComma: true });
                if (errors.length > 0) {
                    console.error(`Ошибка синтаксиса в файле ${fullPath}`);
                    hasErrors = true;
                }
            } catch (err) {
                console.error(`Ошибка синтаксиса в файле ${fullPath}: ${err.message}`);
                hasErrors = true;
            }
        }
    }
}


checkAllJson(translationsDir);

for (const modFolder of fs.readdirSync(translationsDir, { withFileTypes: true })) {
    if (!modFolder.isDirectory()) continue;

    const metaPath = path.join(translationsDir, modFolder.name, "meta.json");
    if (!fs.existsSync(metaPath)) {
        console.error(`В папке ${modFolder.name} отсутствует meta.json`);
        hasErrors = true;
        continue;
    }

    try {
        let content = fs.readFileSync(metaPath, "utf8");
        const errors = [];
        const meta = parse(content, errors, { disallowComments: false, allowTrailingComma: true });
        if (errors.length > 0) {
            console.error(`Ошибка синтаксиса в файле ${metaPath}`);
            hasErrors = true;
            continue;
        }
        if (meta === null || typeof meta !== "object" || Array.isArray(meta)) {
            console.error(`В ${metaPath} meta.json должен быть JSON-объектом`);
            hasErrors = true;
            continue;
        }

        const status = meta["status"];
        if (status === undefined || status === null || !possibleStatuses.includes(status)) {
            console.error(`В ${metaPath} отсутствует или недопустимое поле "status"`);
            hasErrors = true;
            continue;
        }

        const requiredFields = ["nexus"];
        if (status === "planned") {
            requiredFields.push("name");
        } else {
            requiredFields.push("modVersion", "requiresRmt");
        }

        for (const field of requiredFields) {
            if (meta[field] === undefined || meta[field] === null || meta[field] === "") {
                console.error(`В ${metaPath} отсутствует поле "${field}"`);
                hasErrors = true;
            }
        }
    } catch (err) {
        console.error(`Не удалось разобрать ${metaPath}: ${err.message}`);
        hasErrors = true;
    }
}

if (hasErrors) {
    console.error("\nПроверка не пройдена. Исправь ошибки выше.");
    process.exit(1);
} else {
    console.log("Проверка пройдена");
}