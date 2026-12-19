// The Subscribe widget editor in the page editor.
// - The mailing list field applies only in list mode. It is hidden, not removed, so switching
//   back keeps what the editor chose.
// - The "List name:" line shows the list the widget feeds: the page's follower list in page
//   mode, or the chosen mailing list in list mode.
// - The "Ask for a name" field applies only in page mode. A list has its own name setting.
(function () {
    'use strict';
    document.querySelectorAll('[data-cpb-subscribe-mode]').forEach(function (modeSelect) {
        var wrapper = modeSelect.closest('.govuk-details__text');
        if (!wrapper) return;
        var listPanel = wrapper.querySelector('[data-cpb-subscribe-list]');
        var listSelect = wrapper.querySelector('[data-cpb-subscribe-listselect]');
        var nameLine = wrapper.querySelector('[data-cpb-subscribe-listname]');
        var nameValue = wrapper.querySelector('[data-cpb-subscribe-listname-value]');
        var pageLink = wrapper.querySelector('[data-cpb-subscribe-pagelink]');
        var pageFields = wrapper.querySelector('[data-cpb-subscribe-page]');

        function chosenListName() {
            var option = listSelect && listSelect.options[listSelect.selectedIndex];
            var name = option && option.getAttribute('data-list-name');
            return name || nameLine.getAttribute('data-no-list-name');
        }

        function refresh() {
            var isList = modeSelect.value === 'list';
            if (listPanel) listPanel.hidden = !isList;
            if (pageLink) pageLink.hidden = isList;
            if (pageFields) pageFields.hidden = isList;
            if (nameLine && nameValue) {
                nameValue.textContent = isList ? chosenListName() : nameLine.getAttribute('data-page-list-name');
            }
        }

        modeSelect.addEventListener('change', refresh);
        if (listSelect) listSelect.addEventListener('change', refresh);
        refresh();
    });
})();
