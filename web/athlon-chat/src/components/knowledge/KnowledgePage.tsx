import { useEffect, useState, useSyncExternalStore, type DragEvent } from "react";
import { ipcClient } from "../../protocol/ipc";
import {
  knowledgeStore,
  type KnowledgeStateSnapshot,
  type KnowledgeTreeNode,
} from "../../state/knowledgeStore";
import { t } from "../../utils/i18n";

const LONG_MS = 600_000;

export function KnowledgePage() {
  const state = useSyncExternalStore(
    knowledgeStore.subscribe,
    knowledgeStore.getSnapshot,
    knowledgeStore.getSnapshot
  );
  const [moduleName, setModuleName] = useState(state.moduleName ?? "");
  const [moduleDescription, setModuleDescription] = useState(state.moduleDescription ?? "");
  const [entityTypes, setEntityTypes] = useState(state.entityTypesText ?? "");
  const [searchQuery, setSearchQuery] = useState(state.searchQuery ?? "");
  const [dragOver, setDragOver] = useState(false);

  useEffect(() => {
    void ipcClient
      .invoke<Partial<KnowledgeStateSnapshot>>("knowledge.getState")
      .then((snap) => {
        if (snap && typeof snap === "object") knowledgeStore.applyPatch(1, snap);
      })
      .catch(() => {});
    void ipcClient.invoke("knowledge.refresh", undefined, 60_000).catch(() => {});
  }, []);

  useEffect(() => {
    setModuleName(state.moduleName ?? "");
    setModuleDescription(state.moduleDescription ?? "");
  }, [state.selectedModuleId, state.moduleName, state.moduleDescription]);

  useEffect(() => {
    setEntityTypes(state.options?.entityTypesText ?? state.entityTypesText ?? "");
  }, [state.entityTypesText, state.options?.entityTypesText]);

  useEffect(() => {
    setSearchQuery(state.searchQuery ?? "");
  }, [state.searchQuery]);

  const tree = state.tree?.length ? state.tree : modulesAsTree(state.modules);
  const ocrEnabled = state.options?.ocrEnabled ?? state.ocrEnabled ?? false;
  const splitByPage = state.options?.splitByPageEnabled ?? state.splitByPageEnabled ?? false;
  const graphEnabled = state.options?.graphEnabled ?? state.graphEnabled ?? false;

  const setOption = (patch: Record<string, boolean>) => {
    knowledgeStore.updateLocal({
      ...patch,
      options: { ...state.options, ...patch },
    });
    void ipcClient.invoke("knowledge.setOptions", patch).catch(() => {});
  };

  const onDrop = (event: DragEvent) => {
    event.preventDefault();
    setDragOver(false);
    const files = Array.from(event.dataTransfer.files ?? []);
    void importFiles(files).catch(() => {});
  };

  return (
    <div className="native-page knowledge-page" data-testid="knowledge-page">
      <header className="native-page-header">
        <div className="native-page-header-lead">
          <button
            type="button"
            className="native-page-back"
            onClick={() => void ipcClient.invoke("knowledge.navigateChat")}
          >
            ← {t("back", "返回")}
          </button>
          <h1 className="native-page-title">{t("knowledge", "知识库")}</h1>
        </div>
        <button
          type="button"
          className="native-btn"
          disabled={state.isLoading}
          onClick={() => void ipcClient.invoke("knowledge.refresh", undefined, 60_000)}
        >
          {state.isLoading ? t("loading", "加载中…") : t("refresh", "刷新")}
        </button>
      </header>

      <div className="knowledge-layout">
        <aside className="knowledge-left">
          <h2 className="knowledge-section-title">{t("knowledgeModules", "知识空间")}</h2>
          <OptionToggle
            title={t("knowledgeOcr", "上传时对 PDF 图片做 OCR")}
            hint={t("knowledgeOcrHint", "开启后对 PDF 图片做 OCR，关闭则只抽取文字层。")}
            checked={ocrEnabled}
            disabled={Boolean(state.isIndexing)}
            onChange={(checked) => setOption({ ocrEnabled: checked })}
          />
          <OptionToggle
            title={t("knowledgeSplitByPage", "按页分割切片")}
            hint={t("knowledgeSplitHint", "带页标记的文档按页切分；关闭则整篇按固定窗口切分。")}
            checked={splitByPage}
            disabled={Boolean(state.isIndexing)}
            onChange={(checked) => setOption({ splitByPageEnabled: checked })}
          />
          <OptionToggle
            title={t("knowledgeGraph", "导入时构建知识图谱")}
            hint={t("knowledgeGraphHint", "上传和重新索引时抽取实体与关系。查看图谱仍在宿主窗口打开。")}
            checked={graphEnabled}
            disabled={Boolean(state.isIndexing)}
            onChange={(checked) => setOption({ graphEnabled: checked })}
          />
          <div className="native-field">
            <label>{t("entityTypes", "实体类型")}</label>
            <p className="knowledge-hint">
              {t("entityTypesHint", "用逗号分隔。默认 organization, person, geo, event。")}
            </p>
            <input
              value={entityTypes}
              onChange={(e) => setEntityTypes(e.target.value)}
              onBlur={() =>
                void ipcClient.invoke("knowledge.setOptions", { entityTypesText: entityTypes })
              }
            />
          </div>

          {!state.hasModuleSelected ? (
            <div className="native-card">
              <h2>{t("noModules", "还没有知识空间")}</h2>
              <p className="knowledge-hint">{t("noModulesHint", "点击下方按钮创建第一个知识空间。")}</p>
              <button
                type="button"
                className="native-btn native-btn-primary"
                onClick={() =>
                  void ipcClient.invoke(
                    "knowledge.addModule",
                    { name: moduleName, description: moduleDescription },
                    LONG_MS
                  )
                }
              >
                {t("newModule", "新建知识空间")}
              </button>
            </div>
          ) : (
            <>
              <div className="native-field">
                <label>{t("moduleName", "名称")}</label>
                <input value={moduleName} onChange={(e) => setModuleName(e.target.value)} />
              </div>
              <div className="native-field">
                <label>{t("moduleDescription", "描述")}</label>
                <textarea
                  value={moduleDescription}
                  onChange={(e) => setModuleDescription(e.target.value)}
                />
              </div>
              <div className="native-field-row">
                <button
                  type="button"
                  className="native-btn"
                  onClick={() =>
                    void ipcClient.invoke(
                      "knowledge.addModule",
                      { name: moduleName, description: moduleDescription },
                      LONG_MS
                    )
                  }
                >
                  {t("add", "添加")}
                </button>
                <button
                  type="button"
                  className="native-btn"
                  onClick={() => void ipcClient.invoke("knowledge.refresh", undefined, 60_000)}
                >
                  {t("refresh", "刷新")}
                </button>
                <button
                  type="button"
                  className="native-btn native-btn-primary"
                  onClick={() =>
                    void ipcClient.invoke(
                      "knowledge.saveModule",
                      {
                        name: moduleName,
                        description: moduleDescription,
                        moduleId: state.selectedModuleId || state.selectedModule?.id || "",
                      },
                      LONG_MS
                    )
                  }
                >
                  {t("save", "保存")}
                </button>
              </div>
            </>
          )}

          <div
            className={dragOver ? "native-card knowledge-drop is-over" : "native-card knowledge-drop"}
            onDragEnter={(e) => {
              e.preventDefault();
              setDragOver(true);
            }}
            onDragOver={(e) => {
              e.preventDefault();
              setDragOver(true);
            }}
            onDragLeave={() => setDragOver(false)}
            onDrop={onDrop}
          >
            <h2>{t("documents", "文档")}</h2>
            <p className="knowledge-hint">
              {t("dropHint", "将文件拖拽到此处，上传到当前知识空间。")}
            </p>
            <button
              type="button"
              className="native-btn"
              disabled={!state.hasModuleSelected || Boolean(state.isIndexing)}
              onClick={() => void ipcClient.invoke("knowledge.importFiles", undefined, LONG_MS)}
            >
              {t("importFiles", "选择文件…")}
            </button>
            {state.isLoading ? <p className="knowledge-hint">{t("loading", "正在加载知识库…")}</p> : null}
            <ul className="knowledge-tree">
              {tree.map((node) => (
                <TreeNode
                  key={node.id}
                  node={node}
                  selectedModuleId={state.selectedModuleId}
                  selectedDocumentId={state.selectedDocumentId}
                />
              ))}
            </ul>
          </div>
        </aside>

        <section className="knowledge-right">
          <div className="knowledge-right-head">
            <p className="knowledge-status">{state.statusText}</p>
            <div className="knowledge-actions">
              <button
                type="button"
                className="native-btn"
                disabled={!state.canViewGraph}
                onClick={() => void ipcClient.invoke("knowledge.viewGraph", undefined, LONG_MS)}
              >
                {t("viewGraph", "查看图谱")}
              </button>
              <button
                type="button"
                className="native-btn"
                disabled={!state.canRebuildGraph}
                onClick={() => void ipcClient.invoke("knowledge.rebuildGraph", undefined, LONG_MS)}
              >
                {t("rebuildGraph", "重建图谱")}
              </button>
              <button
                type="button"
                className="native-btn"
                disabled={!state.selectedDocumentId || Boolean(state.isIndexing)}
                onClick={() => void ipcClient.invoke("knowledge.reindex", undefined, LONG_MS)}
              >
                {t("reindex", "重新索引")}
              </button>
            </div>
          </div>
          {state.isIndexing ? (
            <div className="knowledge-progress">
              <div className="knowledge-progress-bar">
                <span style={{ width: `${Math.max(0, Math.min(100, state.indexingProgress ?? 0))}%` }} />
              </div>
              <p className="knowledge-hint">{state.indexingProgressText}</p>
            </div>
          ) : null}
          <div className="native-card">
            <div className="knowledge-right-head">
              <h2>{t("preview", "文档预览")}</h2>
              <button
                type="button"
                className="native-btn"
                disabled={!state.selectedDocumentId}
                onClick={() => void ipcClient.invoke("knowledge.getPreview")}
              >
                {t("refreshPreview", "刷新预览")}
              </button>
            </div>
            <pre className="knowledge-preview">{state.documentPreview ?? ""}</pre>
          </div>
          <div className="native-card">
            <h2>{t("searchTest", "检索测试")}</h2>
            <textarea
              rows={3}
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
            />
            <button
              type="button"
              className="native-btn"
              onClick={() =>
                void ipcClient.invoke("knowledge.testSearch", { query: searchQuery }, LONG_MS)
              }
            >
              {t("testSearch", "测试检索")}
            </button>
            <pre className="knowledge-results">{state.searchResults ?? ""}</pre>
          </div>
        </section>
      </div>
    </div>
  );
}

function OptionToggle({
  title,
  hint,
  checked,
  disabled,
  onChange,
}: {
  title: string;
  hint: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
}) {
  return (
    <div className="knowledge-option">
      <div>
        <div className="knowledge-option-title">{title}</div>
        <p>{hint}</p>
      </div>
      <input
        type="checkbox"
        checked={checked}
        disabled={disabled}
        onChange={(e) => onChange(e.target.checked)}
      />
    </div>
  );
}

function TreeNode({
  node,
  selectedModuleId,
  selectedDocumentId,
}: {
  node: KnowledgeTreeNode;
  selectedModuleId?: string | null;
  selectedDocumentId?: string | null;
}) {
  const moduleId = node.moduleId || (node.isModule ? node.id : undefined);
  const documentId = node.isModule ? undefined : node.documentId || node.id;
  const selected = node.isModule
    ? (moduleId === selectedModuleId || node.id === selectedModuleId) && !selectedDocumentId
    : documentId === selectedDocumentId || node.id === selectedDocumentId;
  const label = node.displayName || node.name || node.id;

  return (
    <li>
      <div className="knowledge-tree-row">
        <button
          type="button"
          className={selected ? "is-selected" : undefined}
          onClick={() =>
            void ipcClient.invoke("knowledge.selectNode", {
              id: node.id,
              moduleId,
              documentId,
            })
          }
          onContextMenu={(e) => {
            e.preventDefault();
            void ipcClient.invoke("knowledge.deleteNode", {
              id: node.id,
              moduleId,
              documentId,
            });
          }}
        >
          <span>{node.isModule ? "📁" : "📄"} {label}</span>
          {node.metaText ? <span className="knowledge-meta">{node.metaText}</span> : null}
        </button>
        <button
          type="button"
          className="knowledge-tree-delete"
          aria-label={node.isModule ? t("deleteModule", "删除知识空间") : t("deleteDocument", "删除文档")}
          onClick={() =>
            void ipcClient.invoke("knowledge.deleteNode", {
              id: node.id,
              moduleId,
              documentId,
            })
          }
        >
          ×
        </button>
      </div>
      {node.children && node.children.length > 0 ? (
        <ul>
          {node.children.map((child) => (
            <TreeNode
              key={child.id}
              node={child}
              selectedModuleId={selectedModuleId}
              selectedDocumentId={selectedDocumentId}
            />
          ))}
        </ul>
      ) : null}
    </li>
  );
}

function modulesAsTree(modules: KnowledgeStateSnapshot["modules"]): KnowledgeTreeNode[] {
  return (modules ?? []).map((module) => ({
    id: module.id,
    name: module.name,
    displayName: module.name,
    metaText: module.metaText,
    isModule: true,
    moduleId: module.id,
    children: (module.children ?? []).map((doc) => ({
      ...doc,
      isModule: false,
      displayName: doc.displayName || doc.name,
      documentId: doc.documentId || doc.id,
      moduleId: doc.moduleId || module.id,
    })),
  }));
}

function canSendDroppedFiles(): boolean {
  const webview = window.chrome?.webview as { postMessageWithAdditionalObjects?: unknown } | undefined;
  return typeof webview?.postMessageWithAdditionalObjects === "function";
}

function importFiles(files: File[]) {
  if (files.length === 0) return Promise.resolve();
  if (canSendDroppedFiles()) {
    return ipcClient.invokeWithFiles("knowledge.importFiles", files, undefined, LONG_MS);
  }
  return ipcClient.invoke("knowledge.importFiles", undefined, LONG_MS);
}
