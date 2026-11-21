(() => {
	"use strict";

	const sheet = document.querySelector(".chord-sheet");
	if (!sheet || sheet.dataset.responsivePages === "off") {
		return;
	}

	let sectionKey = 0;
	const blocks = [];
	collectBlocks(sheet, []);
	let scheduled = false;
	let forceLayout = false;
	let previousWidth = 0;
	let previousHeight = 0;
	let renderedPages = [];

	function getState() {
		const height = renderedPages[0]?.getBoundingClientRect().height || document.documentElement.clientHeight;
		const count = renderedPages.length;
		const page = Math.max(0, Math.min(count - 1, Math.floor((window.scrollY + 2) / height)));
		return { page, pageCount: count, atStart: page === 0, atEnd: page >= count - 1 };
	}

	function goToPage(index) {
		const page = renderedPages[Math.max(0, Math.min(renderedPages.length - 1, index))];
		if (page) {
			window.scrollTo({ top: page.getBoundingClientRect().top + window.scrollY, left: 0, behavior: "instant" });
		}
		return getState();
	}

	function moveViewport(direction) {
		const state = getState();
		if ((direction !== -1 && direction !== 1) || state.pageCount === 0) {
			return { ...state, moved: false, boundary: false };
		}
		const boundary = direction < 0 ? state.atStart : state.atEnd;
		if (boundary) {
			window.dispatchEvent(new CustomEvent("menees-chords-boundary", { detail: { direction } }));
			return { ...state, moved: false, boundary: true };
		}
		return { ...goToPage(state.page + direction), moved: true, boundary: false };
	}

	window.meneesChordsViewer = { getState, goToPage, moveViewport };
	function collectBlocks(container, sectionPath) {
		for (const child of Array.from(container.children)) {
			if (child.matches("section.section")) {
				const descriptor = {
					key: String(++sectionKey),
					template: child.cloneNode(false)
				};
				collectBlocks(child, sectionPath.concat(descriptor));
			} else {
				blocks.push({ node: child, sectionPath });
			}
		}
	}

	function appendBlock(column, block) {
		let parent = column;
		for (const descriptor of block.sectionPath) {
			let wrapper = parent.lastElementChild;
			if (!wrapper || wrapper.dataset.paginationSection !== descriptor.key) {
				wrapper = descriptor.template.cloneNode(false);
				wrapper.dataset.paginationSection = descriptor.key;
				parent.appendChild(wrapper);
			}

			parent = wrapper;
		}

		parent.appendChild(block.node);
	}

	function removeBlock(column, block) {
		let parent = block.node.parentElement;
		block.node.remove();
		while (parent && parent !== column && parent.children.length === 0) {
			const next = parent.parentElement;
			parent.remove();
			parent = next;
		}
	}

	function createColumn() {
		const column = document.createElement("div");
		column.className = "song-column";
		return column;
	}

	function createPage() {
		const page = document.createElement("section");
		page.className = "song-page";
		return page;
	}

	function getBreakType(block) {
		return block.node.classList.contains("page-break") ? "page"
			: block.node.classList.contains("column-break") ? "column"
			: null;
	}

	function createUnits() {
		const units = [];
		for (let index = 0; index < blocks.length; index++) {
			const block = blocks[index];
			const unit = [block];
			if ((block.node.classList.contains("section-header") || block.node.classList.contains("section-header-row"))
				&& index + 1 < blocks.length) {
				const next = blocks[index + 1];
				const currentSection = block.sectionPath[block.sectionPath.length - 1]?.key;
				const nextSection = next.sectionPath[next.sectionPath.length - 1]?.key;
				if (!getBreakType(next) && currentSection && currentSection === nextSection) {
					unit.push(next);
					index++;
				}
			}

			units.push(unit);
		}

		return units;
	}

	function getPageMetrics() {
		const probe = createPage();
		probe.style.visibility = "hidden";
		sheet.appendChild(probe);
		const style = getComputedStyle(probe);
		const horizontalPadding = parseFloat(style.paddingInlineStart) + parseFloat(style.paddingInlineEnd);
		const verticalPadding = parseFloat(style.paddingBlockStart) + parseFloat(style.paddingBlockEnd);
		const result = {
			gap: parseFloat(style.columnGap || style.gap) || 0,
			height: probe.clientHeight - verticalPadding,
			width: probe.clientWidth - horizontalPadding
		};
		probe.remove();
		return result;
	}

	function measureColumns(maxHeight) {
		const host = document.createElement("div");
		host.className = "song-layout-measure";
		sheet.appendChild(host);
		const columns = [];
		let column = createColumn();
		let columnBlocks = [];
		let forcePageBefore = false;
		host.appendChild(column);

		function finishColumn() {
			if (columnBlocks.length > 0) {
				columns.push({
					blocks: columnBlocks,
					forcePageBefore,
					width: Math.ceil(column.getBoundingClientRect().width)
				});
				forcePageBefore = false;
			}
		}

		for (const block of blocks) {
			if (block.node.classList.contains("tablature-block")) {
				block.node.classList.remove("oversize-tablature");
				block.node.style.removeProperty("max-block-size");
			}
		}

		for (const unit of createUnits()) {
			const breakType = unit.map(getBreakType).find(type => type);
			if (breakType) {
				finishColumn();
				forcePageBefore ||= breakType === "page";
				column = createColumn();
				columnBlocks = [];
				host.appendChild(column);
				continue;
			}

			if (columnBlocks.length === 0 && unit.every(block => block.node.classList.contains("blank-line"))) {
				continue;
			}

			for (const block of unit) {
				appendBlock(column, block);
				if (block.node.classList.contains("tablature-block") && block.node.getBoundingClientRect().height > maxHeight) {
					block.node.style.maxBlockSize = `${maxHeight}px`;
					block.node.classList.add("oversize-tablature");
				}
			}

			if (columnBlocks.length > 0 && column.getBoundingClientRect().height > maxHeight) {
				for (const block of unit) {
					removeBlock(column, block);
				}

				finishColumn();
				column = createColumn();
				columnBlocks = [];
				host.appendChild(column);
				for (const block of unit) {
					appendBlock(column, block);
				}
			}

			columnBlocks.push(...unit);
		}

		finishColumn();
		host.remove();
		return columns;
	}

	function renderPages(columns, metrics) {
		const configuredMaximum = Number.parseInt(getComputedStyle(sheet).getPropertyValue("--maximum-columns"), 10);
		const maximumColumns = configuredMaximum > 0 ? configuredMaximum : Infinity;
		const fragment = document.createDocumentFragment();
		let page = null;
		let usedWidth = 0;
		let pageCount = 0;

		for (const measured of columns) {
			const width = Math.min(measured.width, metrics.width);
			if (measured.forcePageBefore && page?.children.length > 0) {
				page = null;
			}

			const additionalWidth = page && page.children.length > 0 ? metrics.gap + width : width;
			if (!page || page.children.length >= maximumColumns || (page.children.length > 0 && usedWidth + additionalWidth > metrics.width)) {
				page = createPage();
				fragment.appendChild(page);
				usedWidth = 0;
				pageCount++;
			}

			const column = createColumn();
			column.style.inlineSize = `${width}px`;
			if (measured.width > metrics.width) {
				column.classList.add("oversize-column");
			}

			for (const block of measured.blocks) {
				appendBlock(column, block);
			}

			page.appendChild(column);
			usedWidth += usedWidth === 0 ? width : metrics.gap + width;
		}

		sheet.replaceChildren(fragment);
		renderedPages = Array.from(sheet.children);
		sheet.dataset.pageCount = String(pageCount);
		sheet.dataset.columnCount = String(columns.length);
	}

	function layout(force = false) {
		scheduled = false;
		const viewport = window.visualViewport;
		const width = document.documentElement.clientWidth;
		const height = Math.round(viewport ? viewport.height : window.innerHeight);
		if (width <= 0 || height <= 0) {
			return;
		}

		if (!force && width === previousWidth && height === previousHeight) {
			return;
		}

		sheet.classList.add("is-paginated");
		const metrics = getPageMetrics();
		if (metrics.width <= 0 || metrics.height <= 0) {
			return;
		}

		previousWidth = width;
		previousHeight = height;
		const savedPage = getState().page;
		sheet.replaceChildren();
		const columns = measureColumns(metrics.height);
		renderPages(columns, metrics);
		goToPage(savedPage);
		window.dispatchEvent(new Event("menees-chords-layout"));
	}

	function schedule(force = false) {
		forceLayout ||= force;
		if (!scheduled) {
			scheduled = true;
			requestAnimationFrame(() => {
				const requestedForce = forceLayout;
				forceLayout = false;
				layout(requestedForce);
			});
		}
	}

	window.addEventListener("resize", () => schedule());
	window.visualViewport?.addEventListener("resize", () => schedule());
	if (sheet.dataset.handlePageUpDownKeys === "true") {
		window.addEventListener("keydown", event => {
			if (!event.altKey && !event.ctrlKey && !event.metaKey && !event.shiftKey
				&& (event.key === "PageUp" || event.key === "PageDown")) {
				const direction = event.key === "PageDown" ? 1 : -1;
				event.preventDefault();
				event.stopPropagation();
				moveViewport(direction);
			}
		}, true);
	}
	sheet.addEventListener("menees-chords-repaginate", () => schedule(true));
	if (window.ResizeObserver) {
		new ResizeObserver(() => schedule()).observe(document.documentElement);
	}
	if (document.fonts?.ready) {
		document.fonts.ready.then(() => schedule(true));
	}

	layout(true);
})();
