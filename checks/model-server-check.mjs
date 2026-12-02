import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

const [exe] = process.argv.slice(2);
if (!exe)
    throw new Error("Pass the path to RulesDesk.Importer.exe.");

const directory = await mkdtemp(join(tmpdir(), "rules-desk-import-"));
const model = "fixture-rule-model";
const server = createServer(async (request, response) => {
    response.setHeader("Content-Type", "application/json");
    if (request.method === "GET" && request.url.endsWith("/models")) {
        response.end(JSON.stringify({ data: [{ id: model }] }));
        return;
    }
    if (request.method !== "POST" || !request.url.endsWith("/chat/completions")) {
        response.writeHead(404).end();
        return;
    }
    const chunks = [];
    for await (const chunk of request)
        chunks.push(chunk);
    const input = JSON.parse(Buffer.concat(chunks).toString());
    if (request.url.startsWith("/unsupported/") || input.response_format?.type !== "json_schema"
        || input.response_format.json_schema.schema.required[0] !== "rules" || input.model !== model) {
        response.writeHead(422).end("{}");
        return;
    }
    const excerpt = input.messages.find(message => message.role === "user").content;
    const rules = excerpt.includes("Lantern Guard") ? [{
        title: "Lantern Guard", category: "action", summary: "Hold a lantern high until your next turn.",
        aliases: ["raise a lantern"], evidence: "Hold a lantern above your head"
    }] : [];
    response.end(JSON.stringify({ choices: [{ message: { content: JSON.stringify({ rules }) } }] }));
});

function run(args, expectedCode, message) {
    return new Promise((done, reject) => {
        execFile(resolve(exe), args, {
            timeout: 20000,
            env: { ...process.env, LM_STUDIO_API_TOKEN: "" }
        }, (error, stdout, stderr) => {
            try {
                assert.equal(error?.code ?? 0, expectedCode, stdout + stderr);
                assert.match(stdout + stderr, message);
                done();
            } catch (failure) {
                reject(failure);
            }
        });
    });
}

function simplePdf() {
    const text = "BT /F1 12 Tf 30 220 Td (A synthetic page with no named rules.) Tj ET";
    const objects = [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        `<< /Length ${text.length} >>\nstream\n${text}\nendstream`
    ];
    let pdf = "%PDF-1.4\n";
    const offsets = objects.map((object, index) => {
        const offset = pdf.length;
        pdf += `${index + 1} 0 obj\n${object}\nendobj\n`;
        return `${String(offset).padStart(10, "0")} 00000 n \n`;
    });
    return pdf + `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n${offsets.join("")}`
        + `trailer\n<< /Root 1 0 R /Size ${objects.length + 1} >>\nstartxref\n${pdf.length}\n%%EOF\n`;
}

try {
    await new Promise(done => server.listen(0, "127.0.0.1", done));
    const port = String(server.address().port);
    const base = `http://127.0.0.1:${port}`;
    const custom = ["--server", "custom", "--endpoint"];
    await run(["test", "--port", port], 0, /Structured output verified/);
    await run(["test", "--server", "ollama", "--port", port, "--model", model], 0, /Structured output verified/);
    await run(["test", ...custom, base + "/compatible/"], 0, /Structured output verified/);
    await run(["test", "--port", port, "--model", "missing"], 1, /Model 'missing' is unavailable/);
    await run(["test", ...custom, base + "/unsupported/"], 1, /Structured output failed/);
    await run(["test", ...custom, "https://example.com/v1/"], 1, /loopback/);
    const pdf = join(directory, "synthetic.pdf");
    await writeFile(pdf, simplePdf());
    for (const [index, flags] of [
        ["--port", port],
        ["--server", "ollama", "--port", port],
        [...custom, base + "/compatible/"]
    ].entries()) {
        const out = join(directory, String(index));
        await run(["scan", pdf, "--model", model, "--out", out, ...flags], 2, /Found 0 link matches/);
        const review = JSON.parse(await readFile(join(out, "synthetic.review.json"), "utf8"));
        assert.equal(review.pagesCompleted, 1);
        assert.deepEqual(review.issues, []);
    }
    await new Promise(done => server.close(done));
    await run(["test", "--port", port], 1, /Could not list models/);
    console.log("PASS local model presets, structured output diagnostics, and PDF scan through each endpoint");
} finally {
    server.close();
    await rm(directory, { recursive: true, force: true });
}
