// Простая SPA-логика — загружает items.json и даёт UI для добавления в проект и экспорта JSON.

let library = []; // items library
let project = { categories: [] }; // project structure
const LS_KEY = "betterloot_config_v1";

document.addEventListener("DOMContentLoaded", async () => {
  await loadLibrary();
  bindUI();
  renderLibrary();
  renderCategoriesFilter();
  loadLocalIfExists();
});

async function loadLibrary(){
  try {
    const r = await fetch("items.json");
    if (!r.ok) throw new Error("items.json not found");
    library = await r.json();
  } catch(e){
    console.warn("Не удалось загрузить items.json, используйте добавление вручную.", e);
    library = [];
  }
}

function bindUI(){
  document.getElementById("search").addEventListener("input", renderLibrary);
  document.getElementById("addItemBtn").addEventListener("click", addLibraryItem);
  document.getElementById("addCategory").addEventListener("click", addCategory);
  document.getElementById("exportBtn").addEventListener("click", exportProject);
  document.getElementById("newProject").addEventListener("click", newProject);
  document.getElementById("saveLocal").addEventListener("click", saveLocal);
  document.getElementById("loadLocal").addEventListener("click", loadLocal);
  document.getElementById("fileInput").addEventListener("change", handleFile);
  document.getElementById("importBtn").addEventListener("click", () => document.getElementById("fileInput").click());
  document.getElementById("showAll").addEventListener("click", () => {document.getElementById("search").value=""; renderLibrary();});
  document.getElementById("applyAllDefaults").addEventListener("click", applyDefaultsToSelected);
  document.getElementById("clearProject").addEventListener("click", () => {if(confirm("Очистить проект?")){project={categories:[]}; renderProject();}});
}

function renderLibrary(){
  const container = document.getElementById("itemsList");
  container.innerHTML = "";
  const q = document.getElementById("search").value.trim().toLowerCase();
  const catFilter = document.getElementById("categoryFilter").value;

  const filtered = library.filter(it=>{
    if (q && !(it.display.toLowerCase().includes(q) || (it.short||"").toLowerCase().includes(q))) return false;
    if (catFilter && it.category !== catFilter) return false;
    return true;
  });

  filtered.forEach(it=>{
    const card = document.createElement("div"); card.className="itemCard";
    const h = document.createElement("h4"); h.textContent = it.display;
    const p = document.createElement("p"); p.textContent = `${it.short || ""} · ${it.category || ""}`;
    const btn = document.createElement("button"); btn.textContent = "Добавить в проект";
    btn.onclick = ()=> addToProject(it);
    card.appendChild(h); card.appendChild(p); card.appendChild(btn);
    container.appendChild(card);
  });

  if (filtered.length===0) container.innerHTML = "<p style='color:var(--muted)'>Ничего не найдено.</p>";
}

function renderCategoriesFilter(){
  const sel = document.getElementById("categoryFilter");
  sel.innerHTML = "<option value=''>Все категории</option>";
  const cats = Array.from(new Set(library.map(i=>i.category).filter(Boolean)));
  cats.forEach(c=> {
    const o = document.createElement("option"); o.value=c; o.textContent=c; sel.appendChild(o);
  });
}

function addLibraryItem(){
  const d = document.getElementById("new_displayname").value.trim();
  const s = document.getElementById("new_shortname").value.trim();
  const c = document.getElementById("new_category").value.trim() || "misc";
  if (!d || !s) { alert("Введите имя и shortname"); return; }
  library.unshift({display:d, short:s, category:c});
  renderLibrary();
  renderCategoriesFilter();
  document.getElementById("new_displayname").value="";
  document.getElementById("new_shortname").value="";
  document.getElementById("new_category").value="";
}

function addToProject(item){
  // if no categories — create default
  if (project.categories.length===0){
    project.categories.push({name:"default", items:[]});
  }
  const cat = project.categories[0];
  // item instance in project includes weight, min,max and shortname
  const instance = { display:item.display, short:item.short, min:1, max:1, weight:1, enabled:true };
  cat.items.push(instance);
  renderProject();
}

function renderProject(){
  const wrap = document.getElementById("project");
  wrap.innerHTML = "";
  project.categories.forEach((cat, idx)=>{
    const block = document.createElement("div"); block.className="categoryBlock";
    const head = document.createElement("div"); head.className="categoryHead";
    const title = document.createElement("strong"); title.textContent = `${cat.name} (${cat.items.length})`;
    const right = document.createElement("div");
    const rename = document.createElement("button"); rename.textContent="Переименовать"; rename.onclick = ()=> {
      const nn = prompt("Новое имя категории", cat.name);
      if (nn) { cat.name = nn; renderProject(); }
    };
    const rem = document.createElement("button"); rem.textContent="Удалить"; rem.onclick = ()=> {
      if (confirm("Удалить категорию?")) { project.categories.splice(idx,1); renderProject(); }
    };
    right.appendChild(rename); right.appendChild(rem);
    head.appendChild(title); head.appendChild(right);
    block.appendChild(head);

    const itemsWrap = document.createElement("div"); itemsWrap.className="catItems";
    cat.items.forEach((it, iidx)=>{
      const row = document.createElement("div"); row.className="catItem";
      const chk = document.createElement("input"); chk.type="checkbox"; chk.checked = it.enabled; chk.onchange = ()=> { it.enabled = chk.checked; };
      const meta = document.createElement("div"); meta.className="meta";
      const name = document.createElement("div"); name.textContent = `${it.display} (${it.short})`;
      const controls = document.createElement("div");
      controls.style.display="flex"; controls.style.gap="8px"; controls.style.marginTop="6px";
      const min = createNumber("min", it.min, v=> it.min = v);
      const max = createNumber("max", it.max, v=> it.max = v);
      const weight = createNumber("weight", it.weight, v=> it.weight = v);
      const del = document.createElement("button"); del.textContent="Удалить"; del.onclick = ()=> { if(confirm("Удалить предмет?")) { cat.items.splice(iidx,1); renderProject(); } };
      controls.appendChild(min); controls.appendChild(max); controls.appendChild(weight); controls.appendChild(del);
      meta.appendChild(name); meta.appendChild(controls);
      row.appendChild(chk); row.appendChild(meta);
      itemsWrap.appendChild(row);
    });

    block.appendChild(itemsWrap);
    wrap.appendChild(block);
  });

  // if no categories show placeholder:
  if (project.categories.length===0){
    wrap.innerHTML = "<p style='color:var(--muted)'>Проект пуст. Добавьте категорию или предметы из библиотеки.</p>";
  }
}

function createNumber(label, val, onChange){
  const wrap = document.createElement("div");
  wrap.style.display="flex"; wrap.style.flexDirection="column"; wrap.style.alignItems="flex-start";
  const lab = document.createElement("small"); lab.textContent = label;
  const inp = document.createElement("input"); inp.type="number"; inp.value = val; inp.min=0; inp.onchange = ()=> onChange(parseInt(inp.value||0,10));
  inp.className="num";
  wrap.appendChild(lab); wrap.appendChild(inp);
  return wrap;
}

function addCategory(){
  const name = prompt("Имя категории", "newcat");
  if (!name) return;
  project.categories.push({name:name, items:[]});
  renderProject();
}

function exportProject(){
  // build export structure — generic. You can adapt mapping to BetterLoot required format.
  const exportObj = { generatedAt: new Date().toISOString(), categories: [] };
  project.categories.forEach(cat=>{
    exportObj.categories.push({
      name: cat.name,
      items: cat.items.map(it=> ({
        shortname: it.short || it.display,
        display: it.display,
        min: it.min,
        max: it.max,
        weight: it.weight,
        enabled: !!it.enabled
      }))
    });
  });

  const blob = new Blob([JSON.stringify(exportObj, null, 2)], {type:"application/json;charset=utf-8"});
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url; a.download = "betterloot_config_export.json";
  a.click();
  URL.revokeObjectURL(url);
}

function newProject(){
  if (!confirm("Создать новый проект? Все несохранённые изменения будут потеряны.")) return;
  project = { categories: [] };
  renderProject();
}

function saveLocal(){
  localStorage.setItem(LS_KEY, JSON.stringify(project));
  alert("Сохранено в localStorage");
}

function loadLocal(){
  const data = localStorage.getItem(LS_KEY);
  if (!data){ alert("Нет сохранённых данных"); return; }
  project = JSON.parse(data);
  renderProject();
}

function loadLocalIfExists(){
  const data = localStorage.getItem(LS_KEY);
  if (data){
    if (confirm("Найдено сохранение в localStorage. Загрузить его?")) {
      project = JSON.parse(data);
    }
  }
  renderProject();
}

function handleFile(e){
  const f = e.target.files[0];
  if (!f) return;
  const r = new FileReader();
  r.onload = ()=> {
    try {
      const parsed = JSON.parse(r.result);
      // Try to detect format: if parsed.categories -> import directly
      if (parsed.categories) {
        project = parsed;
      } else if (Array.isArray(parsed)) {
        // maybe array of items -> put into single category
        project = { categories: [{ name:"imported", items: parsed.map(it => ({ display: it.display||it.name||it.short, short: it.short||it.name, min: it.min||1, max: it.max||1, weight: it.weight||1, enabled: true })) }] };
      } else {
        alert("Неизвестный формат JSON. Попробуйте привести к expected structure.");
        return;
      }
      renderProject();
    } catch(err){
      alert("Ошибка парсинга JSON: " + err);
    }
  };
  r.readAsText(f);
  e.target.value = "";
}

function applyDefaultsToSelected(){
  project.categories.forEach(cat=>{
    cat.items.forEach(it=>{
      if (it.enabled){
        if (!it.weight) it.weight = 1;
        if (!it.min) it.min = 1;
        if (!it.max) it.max = 1;
      }
    });
  });
  alert("Дефолты применены");
  renderProject();
}