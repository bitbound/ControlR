// Server startup notices in ControlR.Web.Server write straight to Console instead of through ILogger, so
// the xUnit log provider in TestWebServerBuilder cannot intercept them. Capturing the console attaches
// each write to the test that built the host instead of flooding the run log.
[assembly: CaptureConsole]
