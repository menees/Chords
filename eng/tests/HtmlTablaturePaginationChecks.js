// Runs against the real formatter output and pagination script in WebView2.
(() => {
	try {
		const assert = (value, message) => { if (!value) throw new Error(message); };
		const blocks = [...document.querySelectorAll('.tablature-block')];
		assert(blocks.length === window.expectedTabPassages.length, 'Every tab passage is retained');
		assert(document.querySelectorAll('.song-page').length > 1, 'Fixture exercises multiple pages');
		for (let index = 0; index < blocks.length; index++) {
			const block = blocks[index];
			const lines = [...block.children];
			const column = block.closest('.song-column');
			const page = block.closest('.song-page');
			assert(column && page, 'Passage is placed in a paginated column');
			assert(JSON.stringify(lines.map(line => line.textContent)) === JSON.stringify(window.expectedTabPassages[index]),
				'Literal leading/trailing whitespace, tabs and blank lines survive parsing and pagination');
			assert(lines.every(line => line.tagName === 'PRE' && getComputedStyle(line).whiteSpace === 'pre'), 'Tab lines use preformatted layout');
			assert(lines.every(line => line.closest('.song-column') === column && line.closest('.song-page') === page),
				'All strings of a passage stay in one column on one page');
			const bounds = block.getBoundingClientRect();
			const pageBounds = page.getBoundingClientRect();
			assert(bounds.top >= pageBounds.top - 1 && bounds.bottom <= pageBounds.bottom + 1, 'Passage is not clipped by its page');
			if (block.classList.contains('oversize-tablature')) {
				block.scrollTop = block.scrollHeight;
				assert(block.scrollTop > 0, 'A passage taller than the page has a usable scrollbar');
				const last = lines[lines.length - 1].getBoundingClientRect();
				assert(last.bottom <= bounds.bottom + 1 && last.bottom > bounds.top, 'Final string can be brought into view');
				block.scrollTop = 0;
			} else {
				assert(lines[lines.length - 1].getBoundingClientRect().bottom <= bounds.bottom + 1, 'Complete passage fits');
			}
		}
		const indented = blocks[0].firstElementChild;
		const text = indented.firstChild;
		const range = document.createRange();
		range.setStart(text, text.textContent.search(/\S/));
		range.setEnd(text, text.textContent.search(/\S/) + 1);
		assert(range.getBoundingClientRect().left > indented.getBoundingClientRect().left + 20, 'Leading spaces visibly indent the first chord');
		window.testResult = 'PASS';
	} catch (error) {
		window.testResult = error.stack || String(error);
	}
})();
