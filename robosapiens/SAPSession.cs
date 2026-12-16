using sapfewse;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace RoboSAPiens {
    public record SessionInfo(string server, string client, int sessionNumber);
    
    public sealed class NoSAPSession : ISession
    {
        public SessionInfo? getSessionInfo()
        {
            return null;
        }
    }

    public sealed class SAPSession : ISession {
        public bool isActive;
        GuiConnection connection;
        string idMainWindow;
        ILogger logger;
        Options options;
        string sapClient;
        GuiSession session;
        string systemName;
        SAPWindow window;

        public SAPSession(GuiSession session, GuiConnection connection, Options options, ILogger logger)
        {
            this.connection = connection;
            this.logger = logger;
            this.session = session;
            this.systemName = session.Info.SystemName;
            this.options = options;
            focusOkCode();
            this.window = new SAPWindow(session.ActiveWindow, debug: options.debug);
            sapClient = session.Info.Client;
            isActive = true;
            idMainWindow = "/app/con[0]/ses[0]/wnd[0]";

            for (int i = 0; i < session.Children.Length; i++)
            {
                var element = session.Children.ElementAt(i);

                if (element.Type == "GuiMainWindow")
                {
                    idMainWindow = element.Id;
                    break;
                }
            }
        }

        public void focusOkCode()
        {
            try
            {
                // Focus the OkCode field in order to prevent a GuiCTextField from getting the focus,
                // which changes its width due to the addition of the combo box button
                var okcd = (GuiOkCodeField)session.ActiveWindow.FindByName("okcd", "GuiOkCodeField");
                okcd.SetFocus();
            }
            catch (Exception)
            {
            }
        }

        public SessionInfo getSessionInfo()
        {
            return new SessionInfo(systemName, sapClient, session.Info.SessionNumber);
        }

        bool windowChanged() {
            var currentWindow = session.ActiveWindow;
            
            return window.title != currentWindow.Text || 
                   window.id != currentWindow.Id;
        }

        const int E_PENDING = unchecked((int)0x8000000A);

        bool isBusy()
        {
            try
            {
                return session.Busy;
            }
            catch (COMException ex) when (ex.ErrorCode == E_PENDING)
            {
                return true;
            }
        }

        SAPWindow? getWindow()
        {
            try
            {
                waitUntil(isBusy, busy => busy == false);
                focusOkCode();
                return new SAPWindow(session.ActiveWindow);
            }
            catch (COMException ex) when (ex.ErrorCode == E_PENDING)
            {
                return null;
            }            
        }

        T waitUntil<T>(Func<T> getValue, Func<T, bool> condition, int timeoutMs = 3000, int delayMs = 250)
        {
            var stopWatch = Stopwatch.StartNew();
            while (true)
            {
                var value = getValue();
                if (condition(value)) return value;

                if (stopWatch.ElapsedMilliseconds >= timeoutMs)
                    throw new TimeoutException($"The SAP GUI didn't respond within {timeoutMs}ms.");

                Thread.Sleep(delayMs);
            }
        }

        RobotResult.UIScanFail? updateWindow() {
            try {
                var currentStatusbarId = window.components.getStatusBar()?.id;
                window = waitUntil(getWindow, window => window != null)!;

                if (currentStatusbarId != null && window.type == "GuiModalWindow") {
                    window.setStatusbar(session, currentStatusbarId);
                }

                return null;
            } 
            catch (Exception e){
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new RobotResult.UIScanFail(e);
            }
        }

        RobotResult.UIScanFail? updateComponentsIfWindowChanged() {
            if (windowChanged()) {
                return updateWindow();
            }

            return null;
        }


        private RobotResult.HighlightFail? highlightElement(GuiSession session, IHighlightable element) {
            try
            {
                element.toggleHighlight(session);
                Thread.Sleep(500);
                element.toggleHighlight(session);

                return null;
            }
            catch (Exception e)
            {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new RobotResult.HighlightFail(e);
            }
        }

        void highlightCell(Cell cell)
        {
            cell.highlight(session);
            Thread.Sleep(500);
            cell.highlight(session);
        }

        public RobotResult selectTab(string tabLabel) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tab = window.components.findTab(tabLabel);
            
            if (tab == null) {
                return new Result.SelectTab.NotFound(tabLabel);
            }

            if (options.presenterMode) switch(highlightElement(session, tab)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                tab.select(session);

                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }

                return new Result.SelectTab.Pass(tabLabel);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTab.Exception(e);
            }
        }

        public RobotResult selectMenuItem(string itemPath) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }
            
            var menu = window.components.findMenuItem(itemPath);
            
            if (menu == null) {
                return new Result.SelectMenuItem.NotFound(itemPath);
            }

            try {
                menu.select(session);

                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }

                return new Result.SelectMenuItem.Pass(itemPath);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectMenuItem.Exception(e);
            }
        }

        public RobotResult doubleClickTreeElement(string elementPath) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var treeElement = window.components.findTreeElement(elementPath, session);
            
            if (treeElement == null) {
                return new Result.DoubleClickTreeElement.NotFound(elementPath);
            }

            try {
                treeElement.doubleClick(session);

                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }
                
                return new Result.DoubleClickTreeElement.Pass(elementPath);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.DoubleClickTreeElement.Exception(e);
            }
        }

        public RobotResult expandTreeFolder(string folderPath) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var treeElement = window.components.findTreeElement(folderPath, session);
            
            if (treeElement == null)
                return new Result.ExpandTreeFolder.NotFound(folderPath);

            try {
                treeElement.expand(session);
                return new Result.ExpandTreeFolder.Pass(folderPath);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ExpandTreeFolder.Exception(e);
            }
        }

        public RobotResult readTreeElement(string elementPath, bool tooltip, bool icon) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var treeElement = window.components.findTreeElement(elementPath, session);
            
            if (treeElement == null) {
                return new Result.ReadTreeElement.NotFound(elementPath);
            }

            try {
                var elementText = (tooltip, icon) switch
                {
                    (true, _) => treeElement.getTooltip(session),
                    (_, true) => treeElement.getIcon(session),
                    _ => treeElement.getText(session)
                };
                return new Result.ReadTreeElement.Pass(elementPath, elementText);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadTreeElement.Exception(e);
            }
        }

        public RobotResult selectTreeElement(string elementPath) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var treeElement = window.components.findTreeElement(elementPath, session);
            
            if (treeElement == null) {
                return new Result.SelectTreeElement.NotFound(elementPath);
            }

            try {
                treeElement.select(session);
                return new Result.SelectTreeElement.Pass(elementPath);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTreeElement.Exception(e);
            }
        }

        public RobotResult selectTreeElementMenuEntry(string elementPath, string menuEntry)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var treeElement = window.components.findTreeElement(elementPath, session);
            
            if (treeElement == null) {
                return new Result.SelectTreeElementMenuEntry.NotFound(elementPath);
            }

            try {
                treeElement.selectMenuEntry(session, menuEntry);
                return new Result.SelectTreeElementMenuEntry.Pass(menuEntry);
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTreeElementMenuEntry.Exception(e);
            }
        }

        public RobotResult closeConnection()
        {
            try
            {
                connection.CloseConnection();
                isActive = false;
                return new Result.CloseConnection.Pass(systemName);
            }
            catch (Exception e)
            {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.CloseConnection.Exception(e);
            }
        }

        public RobotResult closeWindow()
        {
            try {
                session.ActiveWindow.Close();
                return new Result.CloseWindow.Pass();
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.CloseWindow.Exception(e);
            }
        }

        public RobotResult doubleClickCell(string rowIndexOrContent, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.DoubleClickCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrContent, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.DoubleClickCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                cell.doubleClick(session);
                // After double-clicking a cell the window contents may change
                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }
                return new Result.DoubleClickCell.Pass(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.DoubleClickCell.Exception(e);
            }
        }

        public RobotResult doubleClickTextField(string label) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theTextField = new TextFieldLocator(label);
            var textField = window.components.findTextField(theTextField, exact: true);

            if (textField == null) {
                return new Result.DoubleClickTextField.NotFound(theTextField.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, textField)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                textField.select(session);
                window.pressKey((int)VKeys.getKeyCombination("F2")!); // Equivalent to double-click
                return new Result.DoubleClickTextField.Pass(theTextField.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.DoubleClickTextField.Exception(e);
            }
        }

        public RobotResult executeTransaction(string tCode, bool withCommandField) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }
            
            try 
            {
                if (withCommandField)
                {
                    var windowId = session.ActiveWindow.Id;
                    var okcd = (GuiOkCodeField)session.FindById($"{windowId}/tbar[0]/okcd");
                    okcd.Text = tCode;
                    if (options.presenterMode)
                    {
                        okcd.Visualize(true);
                        Thread.Sleep(500);
                        okcd.Visualize(false);
                    }
                    pressKeyCombination("Enter", null);
                }
                else
                {
                    session.SendCommand(tCode);
                }

                return new Result.ExecuteTransaction.Pass(tCode);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ExecuteTransaction.Exception(e);
            }
        }

        public string toValidFilename(String filename)
        {
            var forbiddenChars = new List<char>
            {
                '/', '<', '>', ':', '"', '/', '\\', '|', '?', '*'
            };

            return String.Join("", filename.Where(c => !forbiddenChars.Contains(c)));
        }

        public RobotResult exportWindow(string formName, string directory) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var fileName = toValidFilename(formName);
            var formFields = new List<FormField>();

            var buttons = window.components.getAllButtons();
            var labels = window.components.getAllLabels();
            var textFields = window.components.getAllTextFields();

            buttons.ForEach(button => {
                var bottom = button.position.bottom;
                var left = button.position.left;
                var right = button.position.right;
                var top = button.position.top;
                var height = bottom - top;
                var width = right - left;
                formFields.Add(new FormField(button.text, "", button.id, left, top, width, height));
            });

            labels.ForEach(label => {
                var bottom = label.position.bottom;
                var left = label.position.left;
                var right = label.position.right;
                var top = label.position.top;
                var height = bottom - top;
                var width = right - left;
                formFields.Add(new FormField(label.text, "", label.id, left, top, width, height));
            });

            textFields.ForEach(textField => {
                var bottom = textField.position.bottom;
                var left = textField.position.left;
                var right = textField.position.right;
                var top = textField.position.top;
                var height = bottom - top;
                var width = right - left;

                var label = textField.hLabel;
                if (label == "") {
                    var closestLabel = textField.findClosestHorizontalComponent(labels.Cast<ILocatable>().ToList()) as SAPLabel;
                    label = closestLabel?.text ?? "";
                }

                formFields.Add(new FormField(textField.text, label, textField.id, left, top, width, height));
            });

            try {
                Directory.CreateDirectory(directory);
                var jsonPath = Path.Combine(directory, $"{fileName}.json");
                JSON.writeFile(jsonPath, JSON.serialize(formFields, typeof(List<FormField>)));
                var pngPath = Path.Combine(directory, $"{fileName}.png");
                saveScreenshot(pngPath);
                return new Result.ExportWindow.Pass(jsonPath, pngPath);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ExportWindow.Exception(e);
            }
        }

        public RobotResult exportTree(string filePath) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tree = window.components.getTrees().FirstOrDefault();

            if (tree == null) return new Result.ExportTree.NotFound();

            try
            {
                var treeNodes = tree.getAllNodes(session);
                JSON.writeFile(filePath, JSON.serialize(treeNodes, typeof(List<TreeNode>)));
                return new Result.ExportTree.Pass(filePath);
            }
            catch (Exception e)
            {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ExportTree.Exception(e);
            }
        }

        public RobotResult fillCell(string rowIndexOrLabel, string column, string content, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.FillCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.FillCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                if (cell.isChangeable(session))
                {
                    cell.setValue(content, session);
                    return new Result.FillCell.Pass(locator.location);
                }
                return new Result.FillCell.NotChangeable(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.FillCell.Exception(e);
            }
        }

        public RobotResult fillTextEdit(string content) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var textEdit = window.components.getTextEdit();

            if (textEdit == null) {
                return new Result.FillTextEdit.NotFound();
            }

            if (options.presenterMode) switch(highlightElement(session, textEdit)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                if (textEdit.isChangeable(session)) 
                {
                    textEdit.insert(session, content);
                    return new Result.FillTextEdit.Pass();
                }
                return new Result.FillTextEdit.NotChangeable();
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.FillTextEdit.Exception(e);
            }
        }

        public RobotResult fillTextField(string labels, string content, bool exact) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theTextField = new TextFieldLocator(labels);
            var textField = window.components.findTextField(theTextField, exact);

            if (textField == null) {
                return new Result.FillTextField.NotFound(theTextField.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, textField)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                if (textField.isChangeable(session)) {
                    textField.insert(content, session);
                    return new Result.FillTextField.Pass(theTextField.atLocation);
                }
                return new Result.FillTextField.NotChangeable(theTextField.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.FillTextField.Exception(e);
            }
        }

        public RobotResult highlightButton(string label, bool exact, int? tableNumber, bool tooltip) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }
            
            var theButton = new ButtonLocator(label);
            var button = window.components.findButton(theButton, exact, tableNumber, tooltip, session);

            if (button == null) {
                return new Result.HighlightButton.NotFound(theButton.atLocation);
            }

            return highlightElement(session, button) switch {
                RobotResult.HighlightFail(var exception) => 
                    new Result.HighlightButton.Exception(exception),
                _ => new Result.HighlightButton.Pass(theButton.atLocation)
            };
        }

        public RobotResult pressKeyCombination(string keyCombination, int? tableNumber) {
            int? vkey = VKeys.getKeyCombination(keyCombination);
            
            if (vkey == null) {
                return new Result.PressKeyCombination.NotFound(keyCombination);
            }
            
            try 
            {
                if (tableNumber != null)
                {
                    var gridViews = window.components.getGridViews();

                    if (tableNumber > gridViews.Count)
                        return new Result.PressKeyCombination.InvalidTable((int)tableNumber);

                    gridViews.ElementAt((int)tableNumber - 1).pressKey(keyCombination, session);
                }
                else
                {
                    switch(keyCombination)
                    {
                        case "PageDown":
                            window.pressPageDown();
                            break;
                        default:
                            window.pressKey((int)vkey!);
                            break;
                    }
                }

                var stateChangingShourtcuts = new HashSet<string> {"Ctrl+S", "Enter", "F3", "F5", "F8", "F12", "Shift+F3" };

                if (stateChangingShourtcuts.Contains(keyCombination))
                {
                    // Pressing either of these keys may result in the window being rerendered,
                    // and the properties of some components may change.
                    if (!windowChanged()) {
                        switch (updateWindow()) {
                            case RobotResult.UIScanFail exceptionError:
                                return exceptionError;
                        }
                    }
                }

                return new Result.PressKeyCombination.Pass(keyCombination);
            }
            catch (Exception ex) {
                return new Result.PressKeyCombination.Exception(ex);
            }
        }

        public RobotResult pushButton(string label, bool exact, int? tableNumber, bool tooltip) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theButton = new ButtonLocator(label);
            var button = window.components.findButton(theButton, exact, tableNumber, tooltip, session);

            if (button == null) 
            {
                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError: return exceptionError;
                }
            
                button = window.components.findButton(theButton, exact, tableNumber, tooltip, session);
            
                if (button == null) {
                    return new Result.PushButton.NotFound(theButton.atLocation);
                }
            }

            if (options.presenterMode) switch(highlightElement(session, button)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                if (button.isEnabled(session)) {
                    button.push(session);
                }
                else {
                    return new Result.PushButton.NotChangeable(theButton.atLocation);
                }
            } 
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.PushButton.Exception(e);
            }

            try
            {
                // This call throws an exception if the session was detroyed
                var name = session.Name;
                // Pushing a Button may result in the window being rerendered,
                // and the properties of some components may change.
                if (!windowChanged()) {
                    switch (updateWindow()) {
                        case RobotResult.UIScanFail exceptionError:
                            return exceptionError;
                    }
                }
            }
            catch (Exception e) 
            {
                isActive = false;
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
            }

            return new Result.PushButton.Pass(theButton.atLocation);
        }

        public RobotResult pushButtonCell(string rowNumberOrButtonLabel, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.PushButtonCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowNumberOrButtonLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.PushButtonCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            if (!cell.isButtonCell()) {
                return new Result.PushButtonCell.NotAButton(locator.location);
            }

            try {
                if (cell.isChangeable(session))
                {
                    cell.click(session);
                    return new Result.PushButtonCell.Pass(locator.location);
                }
                return new Result.PushButtonCell.NotChangeable(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.PushButtonCell.Exception(e);
            }
        }

        public RobotResult readStatusbar() {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var statusbar = window.components.getStatusBar();

            if (statusbar == null) {
                return new Result.ReadStatusbar.NotFound();
            }

            statusbar = new SAPStatusbar((GuiStatusbar)session.FindById(statusbar.id));

            return new Result.ReadStatusbar.Json(statusbar.getMessage());
        }

        public RobotResult countTableRows(int tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();

            if (tableNumber > tables.Count)
                return new Result.CountTableRows.InvalidTable(tableNumber);

            var table = tables[tableNumber-1];

            try {
                int rowCount = table.getNumRows(session);
                return new Result.CountTableRows.Pass(rowCount);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.CountTableRows.Exception(e);
            }
        }

        public RobotResult readCell(string rowNumberOrButtonLabel, string column, int? tableNumber, bool tooltip, bool icon)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.ReadCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowNumberOrButtonLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.ReadCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                var iconTooltip = (string value) =>
                    {
                        var match = Regex.Match(value, @"@(?<icon>.*?)\\Q(?<tooltip>.*?)@");
                        return new {
                            icon = "@" + match.Groups["icon"].Value + "@", 
                            tooltip = match.Groups["tooltip"].Value
                        };
                    };
                var value = cell.getValue(session);
                var text = value.Contains("\\Q") switch
                {
                    true when icon => iconTooltip(value).icon,
                    true when tooltip => iconTooltip(value).tooltip,
                    _ => value,
                };
                return new Result.ReadCell.Pass(text, locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadCell.Exception(e);
            }
        }

        public RobotResult readCheckBoxCell(string rowNumberOrButtonLabel, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.ReadCheckBoxCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowNumberOrButtonLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.ReadCheckBoxCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                return new Result.ReadCheckBoxCell.Pass(cell.isChecked(session), locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadCheckBoxCell.Exception(e);
            }
        }

        public RobotResult readTextField(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theTextField = new TextFieldLocator(labels);
            var textField = window.components.findTextField(theTextField, exact: true);
            if (textField == null) {
                return new Result.ReadTextField.NotFound(theTextField.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, textField)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                var text = textField.getText(session);
                return new Result.ReadTextField.Pass(text, theTextField.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadTextField.Exception(e);
            }
        }

        public RobotResult readText(string content) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var text = window.components.findLabel(new LabelLocator(content)) ?? 
                       window.components.findTextField(new TextFieldLocator(content), exact: false);

            if (text == null) {
                return new Result.ReadText.NotFound(content);
            }

            if (options.presenterMode) switch(highlightElement(session, text)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                return new Result.ReadText.Pass(text.getText(session));
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadText.Exception(e);
            }
        }

        public RobotResult saveScreenshot(string path) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            try {
                var mainWindow = (GuiFrameWindow)session.FindById(idMainWindow);
                var screenshot = ScreenCapture.saveWindowImage(mainWindow.Handle, idMainWindow != window.id);

                if (path.Equals("LOG"))
                {
                    var img_b64 = Convert.ToBase64String(screenshot);
                    var log_image = $"<img src='data:image/png;base64, {img_b64}' width='100%'>";
                    return new Result.SaveScreenshot.Log(log_image);
                }
                
                if (path.StartsWith(@"\\")) return new Result.SaveScreenshot.UNCPath();

                var directory = Path.GetDirectoryName(path);

                if (directory == @"\") {
                    return new Result.SaveScreenshot.InvalidPath(path);
                }

                if (directory == null) {
                    return new Result.SaveScreenshot.InvalidPath(path);
                }

                if (directory == string.Empty) {
                    return new Result.SaveScreenshot.NoAbsPath(path);
                }

                if (!Path.HasExtension(path)) {
                    path += ".png";
                }

                Directory.CreateDirectory(directory);
                using var writer = new BinaryWriter(File.OpenWrite(path));
                writer.Write(screenshot);

                return new Result.SaveScreenshot.Pass(path);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SaveScreenshot.Exception(e);
            }
        }

        public RobotResult scrollTextFieldContents(string direction, string? untilTextField)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var directions = new HashSet<string> {"UP", "DOWN", "BEGIN", "END"};

            if (!directions.Contains(direction))
            {
                return new Result.ScrollTextFieldContents.InvalidDirection();
            }

            var verticalScrollbar = window.components.getVerticalScrollbar();

            if (verticalScrollbar == null) {
                return new Result.ScrollTextFieldContents.NoScrollbar();
            }

            if (untilTextField != null) {
                var textField = window.components.findTextField(new TextFieldLocator(untilTextField), exact: true);

                if (textField != null) {
                   if (options.presenterMode) switch(highlightElement(session, textField)) {
                        case RobotResult.HighlightFail exceptionError: return exceptionError;
                    }
        
                    return new Result.ScrollTextFieldContents.Pass();
                }
            }

            try
            {
                var scrolled = verticalScrollbar.scroll(session, direction);
                if (scrolled)
                {
                    // Scrolling the window changes the values of some components,
                    // therefore the components have to be scanned to read their current value
                    switch (updateWindow()) {
                        case RobotResult.UIScanFail exceptionError:
                            return exceptionError;
                    }

                    if (untilTextField != null) {
                        return scrollTextFieldContents(direction, untilTextField);
                    }

                    return new Result.ScrollTextFieldContents.Pass();
                }
                else 
                {
                    return new Result.ScrollTextFieldContents.MaximumReached();
                }
            }
            catch (Exception e)
            {
                return new Result.ScrollTextFieldContents.Exception(e);
            }
        }

        public RobotResult scrollWindowHorizontally(string direction)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var directions = new HashSet<string> {"LEFT", "RIGHT", "BEGIN", "END"};

            if (!directions.Contains(direction))
            {
                return new Result.ScrollWindowHorizontally.InvalidDirection();
            }

            var horizontalScrollbar = window.components.getHorizontalScrollbar();

            if (horizontalScrollbar == null) {
                return new Result.ScrollWindowHorizontally.NoScrollbar();
            }

            try
            {
                var scrolled = horizontalScrollbar.scroll(session, direction);
                if (scrolled)
                {
                    return new Result.ScrollWindowHorizontally.Pass();
                }
                else 
                {
                    return new Result.ScrollWindowHorizontally.MaximumReached();
                }
            }
            catch (Exception e)
            {
                return new Result.ScrollWindowHorizontally.Exception(e);
            }
        }

        public RobotResult selectCell(string rowIndexOrCellContent, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.SelectCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrCellContent, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.SelectCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                cell.click(session);
                // After selecting a cell the window contents may change
                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }
                return new Result.SelectCell.Pass(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectCell.Exception(e);
            }
        }

        public RobotResult selectCellValue(string rowIndexOrCellContent, string column, string entry, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.SelectCellValue.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrCellContent, column);
            var cell = window.components.findCell(locator, session, tableNumber);

            if (cell == null) {
                return new Result.SelectCellValue.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                cell.setValue(entry, session);
                var value = cell.getValue(session);

                if (value.Equals(entry)) {
                    return new Result.SelectCellValue.Pass(entry, locator.location);
                }

                return new Result.SelectCellValue.EntryNotFound(entry, locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectCellValue.Exception(e);
            }
        }

        public RobotResult readComboBoxEntry(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theComboBox = new ComboBoxLocator(labels);
            var comboBox = window.components.findComboBox(theComboBox);
            
            if (comboBox == null) {
                return new Result.ReadComboBoxEntry.NotFound(theComboBox.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, comboBox)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                var entry = comboBox.getText(session);
                return new Result.ReadComboBoxEntry.Pass(entry);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.ReadComboBoxEntry.Exception(e);
            }
        }

        public RobotResult selectComboBoxEntry(string labels, string entry) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theComboBox = new ComboBoxLocator(labels);
            var comboBox = window.components.findComboBox(theComboBox);
            
            if (comboBox == null) {
                return new Result.SelectComboBoxEntry.NotFound(theComboBox.atLocation);
            }

            if (!comboBox.contains(entry)) {
                return new Result.SelectComboBoxEntry.EntryNotFound(entry, theComboBox.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, comboBox)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                comboBox.select(entry, session);

                switch (updateWindow()) {
                    case RobotResult.UIScanFail exceptionError:
                        return exceptionError;
                }
                
                return new Result.SelectComboBoxEntry.Pass(entry);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectComboBoxEntry.Exception(e);
            }
        }

        public RobotResult selectTableColumn(string column, int tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();

            if (tables.Count == 0) {
                return new Result.SelectTableColumn.NoTable();
            }

            if (tableNumber > tables.Count)
                return new Result.SelectTableColumn.InvalidTable(tableNumber);

            var table = tables[tableNumber-1];

            if (!table.hasColumn(column)) {
                return new Result.SelectTableColumn.NotFound(column);
            }

            try {
                table.selectColumn(column, session);

                // Selecting a column may result in the window being rerendered,
                // and the properties of some components may change.
                if (!windowChanged()) {
                    switch (updateWindow()) {
                        case RobotResult.UIScanFail exceptionError:
                            return exceptionError;
                    }
                }

                return new Result.SelectTableColumn.Pass(column);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTableColumn.Exception(e);
            }
        }

        public RobotResult selectTableRow(string rowIndexOrLabel, int tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();

            if (tableNumber > tables.Count)
                return new Result.SelectTableRow.InvalidTable(tableNumber);

            var table = tables[tableNumber-1];

            try
            {
                if (new Regex(@"\d,\s?\d").IsMatch(rowIndexOrLabel))
                {
                    var rowIndices = rowIndexOrLabel.Split(",").Select(i => int.Parse(i) - 1).ToList();
                    table.selectRows(rowIndices, session);
                    return new Result.SelectTableRow.Pass(rowIndexOrLabel, rowIndices.Select(i => i + 1).ToList());
                }

                int rowIndex;
                if (Int32.TryParse(rowIndexOrLabel, out rowIndex)) {
                    if (rowIndex > table.getNumRows(session)) {
                        return new Result.SelectTableRow.InvalidIndex(rowIndex);
                    }
                    rowIndex--;
                }
                else {
                    // If the label is a number it must be quoted, so that it is not interpreted as a row number
                    var label = rowIndexOrLabel.Trim('"');
                    var rowLocator = new RowLocator($"= {label}");
                    var cell = table.findCell(rowLocator.locator, session);

                    if (cell == null) return new Result.SelectTableRow.NotFound(rowIndexOrLabel);
                    rowIndex = cell.rowIndex;
                }

                table.selectRow(rowIndex, session);
                
                // Selecting a row may result in the window being rerendered,
                // and the properties of some components may change.
                if (!windowChanged()) {
                    switch (updateWindow()) {
                        case RobotResult.UIScanFail exceptionError:
                            return exceptionError;
                    }
                }

                return new Result.SelectTableRow.Pass(rowIndexOrLabel, rowIndex + 1);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTableRow.Exception(e);
            }
        }

        public RobotResult selectTextField(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theTextField = new TextFieldLocator(labels);
            var textField = window.components.findTextField(theTextField, exact: true);

            if (textField == null) {
                return new Result.SelectTextField.NotFound(theTextField.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, textField)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                textField.select(session);
                return new Result.SelectTextField.Pass(theTextField.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectTextField.Exception(e);
            }
        }
        
        public RobotResult selectText(string content) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var text = window.components.findLabel(new LabelLocator(content)) ?? 
                       window.components.findTextField(new TextFieldLocator(content), exact: false);

            if (text == null) {
                return new Result.SelectText.NotFound(content);
            }

            if (options.presenterMode) switch(highlightElement(session, text)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                text.select(session);
                return new Result.SelectText.Pass(content);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectText.Exception(e);
            }
        }

        public RobotResult selectRadioButton(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theRadioButton = new RadioButtonLocator(labels);
            var radioButton = window.components.findRadioButton(theRadioButton);

            if (radioButton == null) {
                return new Result.SelectRadioButton.NotFound(theRadioButton.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, radioButton)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }

            try {
                if (radioButton.isEnabled(session))
                {
                    radioButton.select(session);

                    // Selecting a radio button may result in the window being rerendered,
                    // and the properties of some components may change.
                    if (!windowChanged())
                    {
                        switch (updateWindow())
                        {
                            case RobotResult.UIScanFail exceptionError:
                                return exceptionError;
                        }
                    }

                    return new Result.SelectRadioButton.Pass(theRadioButton.atLocation);
                }
                return new Result.SelectRadioButton.NotChangeable(theRadioButton.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.SelectRadioButton.Exception(e);
            }
        }

        public RobotResult readCheckBox(string locator) 
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theCheckBox = new CheckBoxLocator(locator);
            var checkBox = window.components.findCheckBox(theCheckBox);
            
            if (checkBox == null) {
                return new Result.ReadCheckBox.NotFound(theCheckBox.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, checkBox)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }
            
            return new Result.ReadCheckBox.Pass(theCheckBox.atLocation, checkBox.isSelected(session));
        }

        public RobotResult tickCheckBox(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theCheckBox = new CheckBoxLocator(labels);
            var checkBox = window.components.findCheckBox(theCheckBox);
            
            if (checkBox == null) {
                return new Result.TickCheckBox.NotFound(theCheckBox.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, checkBox)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }
            
            try {
                if (checkBox.isEnabled(session))
                {
                    checkBox.select(session);
                    return new Result.TickCheckBox.Pass(theCheckBox.atLocation);
                }
                return new Result.TickCheckBox.NotChangeable(theCheckBox.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.TickCheckBox.Exception(e);
            }
        }

        public RobotResult untickCheckBox(string labels) {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var theCheckBox = new CheckBoxLocator(labels);
            var checkBox = window.components.findCheckBox(theCheckBox);
            
            if (checkBox == null) {
                return new Result.UntickCheckBox.NotFound(theCheckBox.atLocation);
            }

            if (options.presenterMode) switch(highlightElement(session, checkBox)) {
                case RobotResult.HighlightFail exceptionError: return exceptionError;
            }
            
            try {
                if (checkBox.isEnabled(session))
                {
                    checkBox.deselect(session);
                    return new Result.UntickCheckBox.Pass(theCheckBox.atLocation);
                }
                return new Result.UntickCheckBox.NotChangeable(theCheckBox.atLocation);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.UntickCheckBox.Exception(e);
            }
        }

        public RobotResult tickCheckBoxCell(string rowIndexOrLabel, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.TickCheckBoxCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);
            
            if (cell == null) {
                return new Result.TickCheckBoxCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                if (cell.isChangeable(session))
                {
                    cell.tickCheckbox(session);
                    return new Result.TickCheckBoxCell.Pass(locator.location);
                }
                return new Result.TickCheckBoxCell.NotChangeable(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.TickCheckBoxCell.Exception(e);
            }
        }

        public RobotResult untickCheckBoxCell(string rowIndexOrLabel, string column, int? tableNumber)
        {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            var tables = window.components.getTables();
            if (tableNumber != null && tableNumber > tables.Count)
                return new Result.UntickCheckBoxCell.InvalidTable((int)tableNumber);

            var locator = CellLocator.of(rowIndexOrLabel, column);
            var cell = window.components.findCell(locator, session, tableNumber);
            
            if (cell == null) {
                return new Result.UntickCheckBoxCell.NotFound(locator.location);
            }

            if (options.presenterMode) highlightCell(cell);

            try {
                if (cell.isChangeable(session))
                {
                    cell.untickCheckbox(session);
                    return new Result.UntickCheckBoxCell.Pass(locator.location);
                }
                return new Result.UntickCheckBoxCell.NotChangeable(locator.location);
            }
            catch (Exception e) {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.UntickCheckBoxCell.Exception(e);
            }
        }

        public RobotResult getWindowText() {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            return new Result.GetWindowText.Pass(window.getMessage());
        }

        public RobotResult getWindowTitle() {
            switch (updateComponentsIfWindowChanged()) {
                case RobotResult.UIScanFail exceptionError: return exceptionError;
            }

            return new Result.GetWindowTitle.Pass(window.title);
        }

        public RobotResult maximizeWindow()
        {
            try
            {
                window.maximize();
                return new Result.MaximizeWindow.Pass();
            }
            catch (Exception e)
            {
                if (options.debug) logger.error(e.Message, e.StackTrace ?? "");
                return new Result.MaximizeWindow.Exception(e);
            }
        }
    }
}
